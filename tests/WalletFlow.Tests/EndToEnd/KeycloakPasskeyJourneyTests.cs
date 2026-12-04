using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WalletFlow.Api.Controllers;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.EndToEnd.KeycloakJourneySteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Attaque les passkeys d'un compte Keycloak (décisions du 4 décembre 2026), sur la vraie base de test avec un faux Keycloak :
// leur liste, et leur retrait par l'API, qui remplace l'action delete_credential de Keycloak, coupée (GR Auth). Seule une passkey
// du compte part, avec une connexion récente, et le journal note chaque retrait.
[Collection(RealDatabaseCollection.Name)]
public class KeycloakPasskeyJourneyTests
{
    private const string PasskeysEndpoint = "/api/account/passkeys";

    // Ajoute une passkey à ce compte du faux Keycloak, et la rend.
    private static KeycloakPasskey AddPasskey(ApiFactoryWithKeycloakTokens api, Guid subject, string? label, DateTime createdAt)
    {
        var passkey = new KeycloakPasskey { Id = Guid.NewGuid(), Label = label, CreatedAt = createdAt };
        api.Keycloak.Get(subject)!.Passkeys[passkey.Id] = passkey;

        return passkey;
    }

    // Compte les retraits de passkey notés au journal pour ce compte Keycloak.
    private static async Task<List<SecurityEvent>> ReadRemovalsAsync(Guid subject)
    {
        await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
        var profileId = (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.KeycloakSubject == subject)).Id;

        return await databaseContext.SecurityEvents.AsNoTracking()
            .Where(row => row.UserId == profileId && row.Type == SecurityEventType.PasskeyRemoval)
            .ToListAsync();
    }

    // La liste donne les passkeys du compte, de la plus ancienne à la plus récente, avec leur nom et leur date, et jamais celles
    // d'un autre compte. Un compte sans passkey reçoit une liste vide.
    [Fact]
    public async Task ListGivesOnlyThePasskeysOfTheAccount()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var otherSubject = Guid.NewGuid();
        var email = CreateUniqueEmail("passkeys-liste");
        var otherEmail = CreateUniqueEmail("passkeys-liste-autre");
        var token = KeycloakTestTokens.Create(subject, email);
        var otherToken = KeycloakTestTokens.Create(otherSubject, otherEmail);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, otherToken)).StatusCode);
            var recent = AddPasskey(api, subject, "iPhone", new DateTime(2026, 12, 3, 8, 0, 0, DateTimeKind.Utc));
            var old = AddPasskey(api, subject, null, new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc));
            AddPasskey(api, otherSubject, "Pixel", new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc));

            var listed = await SendAsync(client, HttpMethod.Get, PasskeysEndpoint, token);

            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            var passkeys = (await listed.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
            Assert.Equal([old.Id, recent.Id], passkeys.Select(passkey => passkey.GetProperty("id").GetGuid()).ToList());
            Assert.Equal(JsonValueKind.Null, passkeys[0].GetProperty("label").ValueKind);
            Assert.Equal("iPhone", passkeys[1].GetProperty("label").GetString());
            Assert.Equal(recent.CreatedAt, passkeys[1].GetProperty("createdAt").GetDateTime().ToUniversalTime());

            var other = await SendAsync(client, HttpMethod.Get, PasskeysEndpoint, otherToken);
            Assert.Single((await other.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
            api.Keycloak.Get(otherSubject)!.Passkeys.Clear();
            Assert.Empty((await (await SendAsync(client, HttpMethod.Get, PasskeysEndpoint, otherToken)).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteAccountAsync(otherEmail);
        }
    }

    // Le retrait d'une passkey du compte la retire chez Keycloak, laisse les autres, et le journal le note (l'adresse IP, absente du
    // serveur de test, est vérifiée par KeycloakPasskeyServiceTests). Un second retrait de la même passkey reçoit 404 et n'ajoute
    // rien au journal.
    [Fact]
    public async Task RemovalTakesOnlyThatPasskeyAndIsJournaled()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("passkeys-retrait");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            var removed = AddPasskey(api, subject, "Ancien téléphone", DateTime.UtcNow.AddDays(-60));
            var kept = AddPasskey(api, subject, "Nouveau téléphone", DateTime.UtcNow.AddDays(-1));

            var response = await SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + removed.Id, token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(KeycloakPasskeysController.RemovedMessage, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
            Assert.Equal([kept.Id], api.Keycloak.Get(subject)!.Passkeys.Keys.ToList());
            Assert.Equal([removed.Id], api.Keycloak.PasskeysRemoved.ToList());
            var journaled = Assert.Single(await ReadRemovalsAsync(subject));
            Assert.Equal(SecurityEventResult.Success, journaled.Result);

            var again = await SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + removed.Id, token);
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
            Assert.Single(await ReadRemovalsAsync(subject));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Une passkey d'un autre compte, un identifiant inconnu ou un identifiant qui n'en est pas un reçoivent 404, comme une adresse
    // inconnue, et la passkey de l'autre reçoit mot pour mot la réponse d'un identifiant inconnu : rien n'est retiré, rien n'est
    // noté (Keycloak ne dit pas à quel compte appartient une passkey, SS §11). La passkey de l'autre compte reste.
    [Fact]
    public async Task PasskeyOfAnotherAccountIsNotFound()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var otherSubject = Guid.NewGuid();
        var email = CreateUniqueEmail("passkeys-autre-compte");
        var otherEmail = CreateUniqueEmail("passkeys-victime");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(otherSubject, otherEmail))).StatusCode);
            var victim = AddPasskey(api, otherSubject, "Téléphone de la victime", DateTime.UtcNow.AddDays(-2));

            var answers = new List<string>();
            foreach (var address in new[] { victim.Id.ToString(), Guid.NewGuid().ToString(), Guid.Empty.ToString(), "pas-un-identifiant" })
            {
                var refused = await SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + address, token);
                Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
                answers.Add(refused.Content.Headers.ContentType + " " + await refused.Content.ReadAsStringAsync());
            }

            Assert.Equal(answers[1], answers[0]);

            Assert.True(api.Keycloak.Get(otherSubject)!.Passkeys.ContainsKey(victim.Id));
            Assert.Empty(api.Keycloak.PasskeysRemoved);
            Assert.Empty(await ReadRemovalsAsync(subject));
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteAccountAsync(otherEmail);
        }
    }

    // Une connexion de plus de 5 minutes ne retire rien : 401 avec la clé qui demande de se reconnecter, et Keycloak n'est pas
    // touché. Un jeton qui ne dit pas quand la connexion a eu lieu est refusé dès son authentification (401). La liste, elle, ne
    // demande pas de connexion récente.
    [Fact]
    public async Task RemovalNeedsARecentKeycloakLogin()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("passkeys-ancienne-connexion");
        var now = DateTimeOffset.UtcNow;

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            var passkey = AddPasskey(api, subject, "iPad", DateTime.UtcNow.AddDays(-3));
            var old = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-6)));
            var undated = KeycloakTestTokens.Create(subject, email, claims => claims.Remove("auth_time"));

            var refused = await SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + passkey.Id, old);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal(["reauthenticationRequired"], await ReadErrorKeysAsync(refused));
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + passkey.Id, undated)).StatusCode);

            Assert.True(api.Keycloak.Get(subject)!.Passkeys.ContainsKey(passkey.Id));
            Assert.Empty(api.Keycloak.PasskeysRemoved);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, PasskeysEndpoint, old)).StatusCode);
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Keycloak en panne : la liste et le retrait répondent 503, sans rien noter au journal ; revenu, le retrait passe.
    [Fact]
    public async Task KeycloakOutageAnswersServiceUnavailable()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("passkeys-panne");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            var passkey = AddPasskey(api, subject, "Clé", DateTime.UtcNow.AddDays(-3));

            api.Keycloak.IsDown = true;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, HttpMethod.Get, PasskeysEndpoint, token)).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + passkey.Id, token)).StatusCode);
            Assert.Empty(await ReadRemovalsAsync(subject));

            api.Keycloak.IsDown = false;
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + passkey.Id, token)).StatusCode);
            Assert.Single(await ReadRemovalsAsync(subject));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Cinq retraits simultanés de la même passkey : un seul la retire et la note au journal, les autres reçoivent 404.
    [Fact]
    public async Task SimultaneousRemovalsJournalOnce()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("passkeys-simultanes");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            var passkey = AddPasskey(api, subject, "Montre", DateTime.UtcNow.AddDays(-3));

            var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
                SendAsync(client, HttpMethod.Delete, PasskeysEndpoint + "/" + passkey.Id, token)));

            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
            Assert.Equal(4, responses.Count(response => response.StatusCode == HttpStatusCode.NotFound));
            Assert.Single(api.Keycloak.PasskeysRemoved);
            Assert.Single(await ReadRemovalsAsync(subject));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }
}
