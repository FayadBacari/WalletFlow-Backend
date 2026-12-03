using System.Net;
using WalletFlow.Application.Persistence;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.Api.KeycloakTokenLogin;

namespace WalletFlow.Tests.Api;

// Vérifie les routes des réglages d'alerte (GR Notif, SS §4 et §6) dans la vraie API, avec une fausse base.
public class AlertSettingsEndpointTests
{
    private const string SettingsEndpoint = "/api/alert-settings";
    private const string ChannelEndpoint = SettingsEndpoint + "/channel";

    // Un utilisateur connecté par un jeton de Keycloak, comme l'application : son client et son compte.
    private sealed record LoggedInUser(HttpClient Client, User Account);

    private static LoggedInUser LogIn(ApiFactoryWithFakes api)
    {
        var tokenUser = LogInWithToken(api, Email);
        var account = tokenUser.Account;
        var client = tokenUser.Client;

        return new LoggedInUser(client, account);
    }

    // Adresse du réglage de ce type d'alerte.
    private static string AlertAddress(string type)
    {
        return SettingsEndpoint + "/alerts/" + type;
    }

    // Envoie ce corps en PUT.
    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string address, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, address);

        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    // Envoie ce texte JSON tel quel : certains corps ne s'écrivent pas avec un objet C#.
    private static async Task<HttpResponseMessage> PutRawAsync(LoggedInUser user, string address, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, address)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        return await user.Client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    // Le choix de ce type dans des réglages lus.
    private static bool IsEnabledIn(JsonElement settings, string type)
    {
        return settings.GetProperty("alerts").EnumerateArray()
            .Single(alert => alert.GetProperty("type").GetString() == type)
            .GetProperty("isEnabled").GetBoolean();
    }

    [Fact]
    public async Task EverySettingsRouteNeedsASession()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(SettingsEndpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PutAsync(client, ChannelEndpoint, new { channel = "phone" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PutAsync(client, AlertAddress("budgetReached"), new { isEnabled = false })).StatusCode);
    }

    // Les 9 types, dans l'ordre de la liste, avec leur nom pour le site, leur libellé et leur choix. Ce sont des données
    // personnelles : aucun navigateur ni intermédiaire ne doit les garder.
    [Fact]
    public async Task SettingsGiveTheTenTypesAndAreNeverCached()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);

        var response = await user.Client.GetAsync(SettingsEndpoint);
        var settings = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("email", settings.GetProperty("channel").GetString());
        var alerts = settings.GetProperty("alerts").EnumerateArray().ToList();
        Assert.Equal(
            new List<string?>
            {
                "budgetReached", "newSuggestion", "bankAuthorizationToRenew",
                "newDevice", "accountLocked", "passwordChange", "emailChange", "twoFactorDeactivation", "backupCodeUse"
            },
            alerts.Select(alert => alert.GetProperty("type").GetString()).ToList());
        Assert.Equal(
            new List<bool> { true, true, true, false, false, false, false, false, false },
            alerts.Select(alert => alert.GetProperty("canBeDisabled").GetBoolean()).ToList());
        Assert.All(alerts, alert => Assert.True(alert.GetProperty("isEnabled").GetBoolean()));
        Assert.Equal("Nouvelle stratégie d'économies", alerts[1].GetProperty("label").GetString());
        Assert.Equal("Utilisation d'un code de secours", alerts[8].GetProperty("label").GetString());
    }

    // Couper une alerte répond avec les réglages à jour, et la remettre aussi.
    [Fact]
    public async Task AlertIsSwitchedOffThenOn()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);

        var off = await PutAsync(user.Client, AlertAddress("newSuggestion"), new { isEnabled = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False(IsEnabledIn(await ReadJsonAsync(off), "newSuggestion"));
        Assert.False(Assert.Single(api.AlertRepository.SavedPreferences).IsEnabled);

        var on = await PutAsync(user.Client, AlertAddress("newSuggestion"), new { isEnabled = true });

        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True(IsEnabledIn(await ReadJsonAsync(on), "newSuggestion"));
        Assert.True(Assert.Single(api.AlertRepository.SavedPreferences).IsEnabled);
        Assert.Equal(AlertKind.NewSuggestion, api.AlertRepository.SavedPreferences[0].Kind);
        Assert.Equal(user.Account.Id, api.AlertRepository.SavedPreferences[0].UserId);
    }

    // GR Notif : une alerte de sécurité ne se désactive pas. La réponse le dit, et rien n'est enregistré.
    [Theory]
    [InlineData("newDevice")]
    [InlineData("accountLocked")]
    [InlineData("passwordChange")]
    [InlineData("emailChange")]
    [InlineData("twoFactorDeactivation")]
    [InlineData("backupCodeUse")]
    public async Task SecurityAlertCannotBeDisabled(string type)
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);

        var response = await PutAsync(user.Client, AlertAddress(type), new { isEnabled = false });

        await AssertProblemTitleAsync(response, HttpStatusCode.Conflict, ErrorMessages.SecurityAlertCannotBeDisabled);
        Assert.Empty(api.AlertRepository.SavedPreferences);
    }

    // Un type inconnu, ou écrit avec d'autres majuscules, répond comme une adresse qui n'existe pas.
    [Theory]
    [InlineData("budget_atteint")]
    [InlineData("BudgetReached")]
    [InlineData("rien")]
    public async Task UnknownTypeIsNotFound(string type)
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);

        var response = await PutAsync(user.Client, AlertAddress(type), new { isEnabled = false });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(api.AlertRepository.SavedPreferences);
    }

    // Le choix doit être écrit : une requête vide, ou un texte à la place du vrai ou faux, ne coupe jamais une alerte.
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"isEnabled\":null}")]
    [InlineData("{\"isEnabled\":\"false\"}")]
    [InlineData("{\"isEnabled\":0}")]
    public async Task MissingOrMalformedChoiceIsRefused(string json)
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);

        var response = await PutRawAsync(user, AlertAddress("budgetReached"), json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(api.AlertRepository.SavedPreferences);
    }

    // GR Notif : le choix du téléphone est gardé pour plus tard. Chaque canal de la liste est accepté.
    [Theory]
    [InlineData("phone", NotificationChannel.Phone)]
    [InlineData("emailAndPhone", NotificationChannel.EmailAndPhone)]
    [InlineData("email", NotificationChannel.Email)]
    public async Task ChosenChannelIsKept(string channel, NotificationChannel expectedChannel)
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);

        var response = await PutAsync(user.Client, ChannelEndpoint, new { channel });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(channel, (await ReadJsonAsync(response)).GetProperty("channel").GetString());
        Assert.Equal(expectedChannel, user.Account.NotificationChannel);
    }

    // Un canal hors de la liste est refusé sur son champ, et le canal ne change pas.
    [Theory]
    [InlineData("{\"channel\":\"sms\"}")]
    [InlineData("{\"channel\":\"Phone\"}")]
    [InlineData("{\"channel\":\"telephone\"}")]
    [InlineData("{\"channel\":null}")]
    [InlineData("{}")]
    public async Task ChannelOutsideTheListIsRefused(string json)
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);

        var response = await PutRawAsync(user, ChannelEndpoint, json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(ErrorMessages.AlertChannelUnknown, body.GetProperty("errors").GetProperty("channel")[0].GetString());
        Assert.Equal(NotificationChannel.Email, user.Account.NotificationChannel);
    }

    // Les réglages d'un utilisateur ne touchent jamais ceux d'un autre : chaque route ne prend que le compte du jeton.
    [Fact]
    public async Task ChoiceOfOneUserLeavesTheOtherUnchanged()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);
        var other = LogInWithToken(api, "autre-reglages@exemple.test");
        var otherAccount = other.Account;
        var otherClient = other.Client;

        await PutAsync(user.Client, AlertAddress("newSuggestion"), new { isEnabled = false });
        await PutAsync(user.Client, ChannelEndpoint, new { channel = "phone" });
        var otherSettings = await ReadJsonAsync(await otherClient.GetAsync(SettingsEndpoint));

        Assert.True(IsEnabledIn(otherSettings, "newSuggestion"));
        Assert.Equal("email", otherSettings.GetProperty("channel").GetString());
        Assert.Equal(NotificationChannel.Email, otherAccount.NotificationChannel);
    }

    // Un canal que d'autres requêtes changent à chaque essai répond 409 : l'ancien canal reste, l'utilisateur peut réessayer.
    [Fact]
    public async Task ChannelThatNeverSavesAsksToRetry()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogIn(api);
        var channelBefore = user.Account.NotificationChannel;
        api.AccountRepository.ChannelChangeConflicts = DatabaseChangesSavingService.MaximumTries;

        var response = await PutAsync(user.Client, ChannelEndpoint, new { channel = "phone" });

        await AssertProblemTitleAsync(response, HttpStatusCode.Conflict, ErrorMessages.AccountChangedMeanwhile);
        Assert.Equal(channelBefore, user.Account.NotificationChannel);
    }
}
