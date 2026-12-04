using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Authentication;
using WalletFlow.Application.AccountDeletion;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.EndToEnd.KeycloakJourneySteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Parcourt l'API avec un vrai Keycloak (étape B5, stratégie §12), sur un realm d'essai copié du realm du dépôt : de vrais jetons,
// signés par les clés de Keycloak et relus chez lui, et la vraie API d'administration. Lancés seulement sur demande
// (KEYCLOAK_TESTS=1) : sans la variable, ils sont ignorés avec la raison ; avec elle, ils échouent si Keycloak ne répond pas.
[Collection(RealDatabaseCollection.Name)]
public class RealKeycloakJourneyTests
{
    private const string Password = "Parcours-Keycloak-2026!";
    private const string EmailChangedSubject = "L'adresse e-mail de ton compte WalletFlow a changé";

    // La vie d'un compte avec le vrai Keycloak : le profil naît après les CGU, l'installation s'enregistre, les données se lisent
    // et s'exportent ; l'adresse changée chez Keycloak se recopie et l'ancienne est prévenue ; la demande de suppression ferme les
    // sessions chez Keycloak et rend l'ancien jeton inutile ; l'effacement efface le compte chez Keycloak puis en base.
    [Fact]
    public async Task AccountLivesThroughARealKeycloak()
    {
        Assert.SkipUnless(RealKeycloakRealm.IsRequested, RealKeycloakRealm.SkipReason);
        await using var realm = await RealKeycloakRealm.CreateAsync();
        using var api = new ApiFactoryWithRealKeycloak(realm);
        var client = api.CreateClient();
        var email = CreateUniqueEmail("keycloak-reel");
        var newEmail = CreateUniqueEmail("keycloak-reel-nouvelle");
        var installation = Guid.NewGuid().ToString();

        try
        {
            var subject = await realm.CreateUserAsync(email, Password);
            var token = (await realm.LogInAsync(email, Password))["access_token"]!.GetValue<string>();

            var withoutProfile = await SendWithInstallationAsync(client, HttpMethod.Get, ProfileEndpoint, token, installation);
            Assert.Equal(["profileRequired"], await ReadErrorKeysAsync(withoutProfile));
            Assert.Equal(HttpStatusCode.OK, (await SendWithBodyAsync(client, HttpMethod.Post, ProfileEndpoint, token, installation, new { acceptsTerms = true, confirmsAdult = true })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + installation, token)).StatusCode);
            var categories = await SendWithInstallationAsync(client, HttpMethod.Get, CategoriesEndpoint, token, installation);
            Assert.Equal(8, (await categories.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength());
            var export = await SendWithBodyAsync(client, HttpMethod.Post, "/api/account/export", token, installation, new { });
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);

            await realm.ChangeEmailAsync(subject, newEmail);
            var renewed = await realm.LogInAsync(newEmail, Password);
            var newToken = renewed["access_token"]!.GetValue<string>();
            var profile = await SendWithInstallationAsync(client, HttpMethod.Get, ProfileEndpoint, newToken, installation);
            Assert.Equal(newEmail, (await profile.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, EmailChangedSubject).Count == 1);

            Assert.Equal(HttpStatusCode.OK, (await SendWithBodyAsync(client, HttpMethod.Post, "/api/account/delete", newToken, installation, new { })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, await realm.RefreshAsync(renewed["refresh_token"]!.GetValue<string>()));
            var oldToken = await SendWithInstallationAsync(client, HttpMethod.Get, ProfileEndpoint, newToken, installation);
            Assert.Equal(["reauthenticationRequired"], await ReadErrorKeysAsync(oldToken));

            Guid userId;
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                var requestedAt = DateTime.UtcNow - AccountDeletionRules.ErasureDelay - AccountErasureService.KeycloakMargin - TimeSpan.FromMinutes(1);
                await databaseContext.Database.ExecuteSqlAsync($"UPDATE utilisateur SET date_demande_suppression = {requestedAt} WHERE sujet_keycloak = {subject}");
                userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
            }

            using (var scope = api.Services.CreateScope())
            {
                Assert.True(await scope.ServiceProvider.GetRequiredService<AccountErasureService>().EraseAsync(userId));
            }

            Assert.False(await realm.UserExistsAsync(subject));
            await using var checkContext = LocalTestDatabase.CreateDatabaseContext();
            Assert.False(await checkContext.Users.AnyAsync(row => row.Id == userId));
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteAccountAsync(newEmail);
            await DeleteQueuedEmailsToAsync(email);
            await DeleteQueuedEmailsToAsync(newEmail);
        }
    }

    // Le retrait d'une passkey avec le vrai Keycloak (décisions du 4 décembre 2026) : la liste la donne avec son nom ; l'identifiant
    // du mot de passe, envoyé à sa place, reçoit 404 et le mot de passe reste ; la passkey part, seule, le journal le note, et la
    // connexion par mot de passe marche encore. Le client de l'API lit aussi la date d'activation de l'application
    // d'authentification d'un autre compte, celle que l'administration compare à la connexion.
    [Fact]
    public async Task OnlyAPasskeyLeavesThroughARealKeycloak()
    {
        Assert.SkipUnless(RealKeycloakRealm.IsRequested, RealKeycloakRealm.SkipReason);
        await using var realm = await RealKeycloakRealm.CreateAsync();
        using var api = new ApiFactoryWithRealKeycloak(realm);
        var client = api.CreateClient();
        var email = CreateUniqueEmail("keycloak-reel-passkey");
        var installation = Guid.NewGuid().ToString();

        try
        {
            var subject = await realm.CreateUserAsync(email, Password, RealKeycloakRealm.ImportedPasskey("Passkey d'essai"));
            var token = (await realm.LogInAsync(email, Password))["access_token"]!.GetValue<string>();
            Assert.Equal(HttpStatusCode.OK, (await SendWithBodyAsync(client, HttpMethod.Post, ProfileEndpoint, token, installation, new { acceptsTerms = true, confirmsAdult = true })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + installation, token)).StatusCode);

            var listed = (await (await SendWithInstallationAsync(client, HttpMethod.Get, "/api/account/passkeys", token, installation)).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
            var passkey = Assert.Single(listed);
            Assert.Equal("Passkey d'essai", passkey.GetProperty("label").GetString());
            var passwordId = (await realm.ReadCredentialsAsync(subject)).Single(credential => credential.Type == "password").Id;

            var refused = await SendWithInstallationAsync(client, HttpMethod.Delete, "/api/account/passkeys/" + passwordId, token, installation);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            var removed = await SendWithInstallationAsync(client, HttpMethod.Delete, "/api/account/passkeys/" + passkey.GetProperty("id").GetGuid(), token, installation);
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);

            Assert.Equal(["password"], (await realm.ReadCredentialsAsync(subject)).Select(credential => credential.Type).ToList());
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                var profileId = (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.KeycloakSubject == subject)).Id;
                Assert.Equal(1, await databaseContext.SecurityEvents.CountAsync(row => row.UserId == profileId && row.Type == SecurityEventType.PasskeyRemoval));
            }

            Assert.True((await realm.LogInAsync(email, Password)).ContainsKey("access_token"));

            var withApp = await realm.CreateUserAsync(CreateUniqueEmail("keycloak-reel-application"), Password, RealKeycloakRealm.ImportedAuthenticatorApp());
            var appAddedAt = (await realm.ReadCredentialsAsync(withApp)).Single(credential => credential.Type == "otp").CreatedAt;
            using var scope = api.Services.CreateScope();
            var state = await scope.ServiceProvider.GetRequiredService<IKeycloakAccounts>().FindAsync(withApp);
            Assert.True(state!.IsTwoFactorEnabled);
            Assert.Equal(appAddedAt, state.TwoFactorEnabledAt);
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // De vrais jetons du même Keycloak, mais pas faits pour l'API, sont refusés : le jeton d'identité, et le jeton du compte de
    // service de walletflow-serveur (autre client, sans l'audience de l'API).
    [Fact]
    public async Task RealTokensNotMadeForTheApiAreRefused()
    {
        Assert.SkipUnless(RealKeycloakRealm.IsRequested, RealKeycloakRealm.SkipReason);
        await using var realm = await RealKeycloakRealm.CreateAsync();
        using var api = new ApiFactoryWithRealKeycloak(realm);
        var client = api.CreateClient();
        var email = CreateUniqueEmail("keycloak-reel-refus");
        await realm.CreateUserAsync(email, Password);
        var tokens = await realm.LogInAsync(email, Password);

        foreach (var refused in new[] { tokens["id_token"]!.GetValue<string>(), await realm.ServerTokenAsync() })
        {
            var response = await SendWithInstallationAsync(client, HttpMethod.Get, ProfileEndpoint, refused, Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var accepted = await SendWithInstallationAsync(client, HttpMethod.Get, ProfileEndpoint, tokens["access_token"]!.GetValue<string>(), Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, accepted.StatusCode);
        Assert.Equal(["profileRequired"], await ReadErrorKeysAsync(accepted));
    }

    // Envoie une requête avec ce jeton, cette installation et ce corps JSON.
    private static async Task<HttpResponseMessage> SendWithBodyAsync(HttpClient client, HttpMethod method, string path, string token, string installation, object body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = KeycloakTestTokens.AsHeader(token);
        request.Headers.Add(WalletFlowAuthentication.InstallationHeader, installation);

        return await client.SendAsync(request);
    }
}
