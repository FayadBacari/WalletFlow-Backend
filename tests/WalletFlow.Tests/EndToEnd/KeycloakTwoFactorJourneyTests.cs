using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WalletFlow.Api.Controllers;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.EndToEnd.KeycloakJourneySteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Attaque la double authentification d'un compte Keycloak (décisions du 2 décembre 2026), sur la vraie base de test : sa
// désactivation par l'API, qui retire aussi les codes de secours (GR Auth), et son état lu chez Keycloak par le profil et l'export.
[Collection(RealDatabaseCollection.Name)]
public class KeycloakTwoFactorJourneyTests
{
    private const string TwoFactorEndpoint = "/api/account/two-factor";
    private const string ExportEndpoint = "/api/account/export";
    private const string DeactivatedSubject = "La double authentification de ton compte WalletFlow est désactivée";

    // La désactivation retire l'application et les codes de secours chez Keycloak, prévient l'utilisateur une fois, et le journal
    // la note. Le profil le dit aussitôt. Une seconde demande reçoit 409, sans alerte, mais retire quand même des codes restés
    // seuls.
    [Fact]
    public async Task RemovalTakesTheAppAndTheBackupCodesThenWarnsOnce()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("double-keycloak");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            api.Keycloak.Get(subject)!.IsTwoFactorEnabled = true;
            Assert.True((await ReadProfileAsync(client, token)).GetProperty("isTwoFactorEnabled").GetBoolean());

            var removed = await SendAsync(client, HttpMethod.Delete, TwoFactorEndpoint, token);
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
            Assert.Equal(KeycloakTwoFactorController.DeactivatedMessage, (await removed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
            Assert.False(api.Keycloak.Get(subject)!.IsTwoFactorEnabled);
            Assert.Equal([subject], api.Keycloak.TwoFactorRemoved.ToList());
            Assert.False((await ReadProfileAsync(client, token)).GetProperty("isTwoFactorEnabled").GetBoolean());

            var again = await SendAsync(client, HttpMethod.Delete, TwoFactorEndpoint, token);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Equal(2, api.Keycloak.TwoFactorRemoved.Count);

            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, DeactivatedSubject).Count == 1);
            await Task.Delay(500);
            Assert.Single(api.EmailSender.FindSentEmailsTo(email, DeactivatedSubject));
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var profile = await databaseContext.Users.AsNoTracking().SingleAsync(row => row.KeycloakSubject == subject);
            Assert.Equal(1, await databaseContext.SecurityEvents.CountAsync(row =>
                row.UserId == profile.Id && row.Type == SecurityEventType.TwoFactorDeactivation && row.Result == SecurityEventResult.Success));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Une connexion de plus de 5 minutes ne désactive rien : 401 avec la clé qui demande de se reconnecter, et Keycloak n'est pas
    // touché. Une session du site reçoit 403 : sa double authentification se désactive avec son mot de passe et un code.
    [Fact]
    public async Task RemovalNeedsARecentKeycloakLogin()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("double-keycloak-ancienne");
        var now = DateTimeOffset.UtcNow;

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            api.Keycloak.Get(subject)!.IsTwoFactorEnabled = true;
            var old = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-6)));

            var refused = await SendAsync(client, HttpMethod.Delete, TwoFactorEndpoint, old);

            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal(["reauthenticationRequired"], await ReadErrorKeysAsync(refused));
            Assert.True(api.Keycloak.Get(subject)!.IsTwoFactorEnabled);
            Assert.Empty(api.Keycloak.TwoFactorRemoved);
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Keycloak en panne : la désactivation et l'export répondent 503, sans rien noter au journal ; le profil se lit quand même,
    // avec un état de la double authentification inconnu. Revenu, l'export donne l'état de Keycloak, pas celui de la base.
    [Fact]
    public async Task TwoFactorStateComesFromKeycloak()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("double-keycloak-etat");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            api.Keycloak.Get(subject)!.IsTwoFactorEnabled = true;

            api.Keycloak.IsDown = true;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, HttpMethod.Delete, TwoFactorEndpoint, token)).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, HttpMethod.Post, ExportEndpoint, token, new { })).StatusCode);
            Assert.Equal(JsonValueKind.Null, (await ReadProfileAsync(client, token)).GetProperty("isTwoFactorEnabled").ValueKind);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                var profileId = (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.KeycloakSubject == subject)).Id;
                Assert.False(await databaseContext.SecurityEvents.AnyAsync(row =>
                    row.UserId == profileId && (row.Type == SecurityEventType.DataExport || row.Type == SecurityEventType.TwoFactorDeactivation)));
            }

            api.Keycloak.IsDown = false;
            var exported = await SendAsync(client, HttpMethod.Post, ExportEndpoint, token, new { });
            Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
            Assert.True((await exported.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("profile").GetProperty("isTwoFactorEnabled").GetBoolean());
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Cinq demandes simultanées, qui lisent toutes chez Keycloak une double authentification encore activée : une seule prévient,
    // les autres repassent après elle, relisent l'état et reçoivent 409 ; le journal n'a qu'une désactivation.
    [Fact]
    public async Task SimultaneousRemovalsWarnOnce()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("double-keycloak-simultanee");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            api.Keycloak.Get(subject)!.IsTwoFactorEnabled = true;
            api.Keycloak.ReadDelay = TimeSpan.FromMilliseconds(300);

            var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(client, HttpMethod.Delete, TwoFactorEndpoint, token)));

            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
            Assert.Equal(4, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, DeactivatedSubject).Count == 1);
            await Task.Delay(500);
            Assert.Single(api.EmailSender.FindSentEmailsTo(email, DeactivatedSubject));
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var profileId = (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.KeycloakSubject == subject)).Id;
            Assert.Equal(1, await databaseContext.SecurityEvents.CountAsync(row => row.UserId == profileId && row.Type == SecurityEventType.TwoFactorDeactivation));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Lit le profil avec ce jeton.
    private static async Task<JsonElement> ReadProfileAsync(HttpClient client, string token)
    {
        var response = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
