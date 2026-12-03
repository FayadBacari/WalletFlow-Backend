using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Controllers;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Api.ApiTestValues;

namespace WalletFlow.Tests.Api;

// Vérifie la route du lien du support qui désactive la double authentification (GR Auth, SS §2 et §6) dans la vraie API, avec une
// fausse base et un faux Keycloak : elle s'ouvre sans jeton, demande le mot de passe, que Keycloak vérifie, et répond à chaque
// refus sur son champ.
public class TwoFactorSupportLinkEndpointTests
{
    private const string LinkEndpoint = "/api/account/disable-two-factor";
    private const string KeycloakPassword = "Mot-De-Passe-Keycloak-1";

    // Ajoute un profil dont le compte Keycloak a la double authentification et un mot de passe de 30 jours, et le lien que le
    // support lui a fait envoyer. Renvoie le compte chez Keycloak et le jeton du lien.
    private static (FakeKeycloakAccounts.FakeAccount Keycloak, string Token) AddAccountWithLink(ApiFactoryWithFakes api)
    {
        var now = api.Clock.GetUtcNow().UtcDateTime;
        var subject = Guid.NewGuid();
        var account = new User(subject, Email, new TermsAcceptance(TermsOfUse.CurrentVersion, now));
        api.AccountRepository.SavedUsers.Add(account);
        var keycloakAccount = api.Keycloak.Add(subject, Email, password: KeycloakPassword);
        keycloakAccount.IsTwoFactorEnabled = true;
        keycloakAccount.PasswordSetAt = now.AddDays(-30);
        var generated = api.Services.GetRequiredService<ISecureTokenGenerator>().GenerateToken();
        api.AccountRepository.SavedEmailTokens.Add(new EmailToken
        {
            Type = EmailTokenType.TwoFactorDeactivation,
            TokenHash = generated.Hash,
            ExpiresAt = api.Clock.GetUtcNow().UtcDateTime + EmailTokenValidityDurations.TwoFactorDeactivationLink,
            UserId = account.Id
        });

        return (keycloakAccount, generated.Token);
    }

    // Crée un client sans jeton, qui écrit depuis cette adresse IP.
    private static HttpClient CreateVisitorClient(ApiFactoryWithFakes api, string ipAddress)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add(VisitorAddressStartupFilter.VisitorAddressHeader, ipAddress);

        return client;
    }

    // Lit le message d'erreur de ce champ dans une réponse 400.
    private static async Task<string?> ReadFieldErrorAsync(HttpResponseMessage response, string fieldName)
    {
        var errors = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors");

        return errors.TryGetProperty(fieldName, out var fieldErrors) ? fieldErrors[0].GetString() : null;
    }

    // Sans jeton, le bon mot de passe désactive la double authentification chez Keycloak.
    [Fact]
    public async Task RightPasswordDisablesTwoFactorWithoutToken()
    {
        using var api = new ApiFactoryWithFakes();
        var (account, token) = AddAccountWithLink(api);

        var response = await CreateVisitorClient(api, "192.0.2.50").PostAsJsonAsync(LinkEndpoint, new { token = token, password = KeycloakPassword });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TwoFactorSupportLinkController.TwoFactorDisabledMessage,
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());
        Assert.False(account.IsTwoFactorEnabled);
        Assert.Equal([account.Subject], api.Keycloak.TwoFactorRemoved);
    }

    // Un mauvais mot de passe répond sur son champ ; le 5e annule le lien, ce que dit le champ du lien.
    [Fact]
    public async Task WrongPasswordsAnswerOnTheirFieldThenCancelTheLink()
    {
        using var api = new ApiFactoryWithFakes();
        var (account, token) = AddAccountWithLink(api);
        var client = CreateVisitorClient(api, "192.0.2.51");

        for (var tryNumber = 1; tryNumber <= 4; tryNumber++)
        {
            var wrong = await client.PostAsJsonAsync(LinkEndpoint, new { token = token, password = WrongPassword });
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
            Assert.Equal(ErrorMessages.WrongCurrentPassword, await ReadFieldErrorAsync(wrong, "password"));
        }

        var fifth = await client.PostAsJsonAsync(LinkEndpoint, new { token = token, password = WrongPassword });
        var afterwards = await client.PostAsJsonAsync(LinkEndpoint, new { token = token, password = KeycloakPassword });

        Assert.Equal(ErrorMessages.TwoFactorLinkCancelled, await ReadFieldErrorAsync(fifth, "token"));
        Assert.Equal(ErrorMessages.TwoFactorLinkNoLongerValid, await ReadFieldErrorAsync(afterwards, "token"));
        Assert.True(account.IsTwoFactorEnabled);
    }

    // Un mot de passe changé chez Keycloak il y a moins de 7 jours arrête le lien, ce que dit le champ du lien.
    [Fact]
    public async Task RecentPasswordChangeIsSaidOnTheLinkField()
    {
        using var api = new ApiFactoryWithFakes();
        var (account, token) = AddAccountWithLink(api);
        account.PasswordSetAt = api.Clock.GetUtcNow().UtcDateTime.AddDays(-1);

        var response = await CreateVisitorClient(api, "192.0.2.52").PostAsJsonAsync(LinkEndpoint, new { token = token, password = KeycloakPassword });

        Assert.Equal(ErrorMessages.TwoFactorLinkAfterPasswordChange, await ReadFieldErrorAsync(response, "token"));
        Assert.True(account.IsTwoFactorEnabled);
    }

    // SS §6 : 10 essais par heure et par adresse IP ; le 11e reçoit « trop de requêtes », et une autre adresse a son compteur.
    [Fact]
    public async Task EleventhTryFromTheSameAddressIsRefused()
    {
        using var api = new ApiFactoryWithFakes();
        var client = CreateVisitorClient(api, "192.0.2.53");

        for (var tryNumber = 1; tryNumber <= 10; tryNumber++)
        {
            var response = await client.PostAsJsonAsync(LinkEndpoint, new { token = "lien-inconnu-" + tryNumber, password = KeycloakPassword });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var eleventh = await client.PostAsJsonAsync(LinkEndpoint, new { token = "lien-inconnu-11", password = KeycloakPassword });
        var otherAddress = await CreateVisitorClient(api, "192.0.2.54").PostAsJsonAsync(LinkEndpoint, new { token = "lien-inconnu", password = KeycloakPassword });

        Assert.Equal(HttpStatusCode.TooManyRequests, eleventh.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, otherAddress.StatusCode);
    }

    // SS §6 : la route n'accepte que du JSON.
    [Fact]
    public async Task LinkRouteAcceptsOnlyJson()
    {
        using var api = new ApiFactoryWithFakes();
        var (account, token) = AddAccountWithLink(api);
        var form = new FormUrlEncodedContent(new Dictionary<string, string> { { "token", token }, { "password", KeycloakPassword } });

        var response = await CreateVisitorClient(api, "192.0.2.55").PostAsync(LinkEndpoint, form);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.True(account.IsTwoFactorEnabled);
    }

    // Un lien ou un mot de passe absent est refusé avant toute lecture.
    [Fact]
    public async Task MissingFieldsAreRefused()
    {
        using var api = new ApiFactoryWithFakes();

        var response = await CreateVisitorClient(api, "192.0.2.56")
            .PostAsync(LinkEndpoint, new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(await ReadFieldErrorAsync(response, "token"));
        Assert.NotNull(await ReadFieldErrorAsync(response, "password"));
    }
}
