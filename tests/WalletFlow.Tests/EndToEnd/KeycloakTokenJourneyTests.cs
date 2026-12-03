using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Contracts;
using WalletFlow.Application.AccountDeletion;
using WalletFlow.Application.Emails;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Persistence;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Tests.Api;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.EndToEnd.KeycloakJourneySteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Attaque l'API avec des jetons de Keycloak, sur la vraie base de test (étape B2, stratégie §12) : chaque jeton mal fait est
// refusé, un profil naît une seule fois après les CGU, un compte ne voit que ses données, l'API ne pose jamais de cookie, et une
// demande de suppression rend les anciens jetons inutiles.
[Collection(RealDatabaseCollection.Name)]
public class KeycloakTokenJourneyTests
{

    // Un jeton valable passe ; chaque jeton qui triche sur un seul point est refusé (401), sans dire pourquoi.
    [Fact]
    public async Task EveryFlawedTokenIsRefused()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("jeton-refuse");

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            var now = DateTimeOffset.UtcNow;
            var refusedTokens = new Dictionary<string, string>
            {
                ["mal formé"] = "abc.def.ghi",
                ["expiré"] = KeycloakTestTokens.Create(subject, email, claims =>
                {
                    claims["iat"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-10));
                    claims["nbf"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-10));
                    claims["exp"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-2));
                }),
                ["pas encore valable"] = KeycloakTestTokens.Create(subject, email, claims => claims["nbf"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(2))),
                ["sans expiration"] = KeycloakTestTokens.Create(subject, email, claims => claims["exp"] = null),
                ["autre émetteur"] = KeycloakTestTokens.Create(subject, email, claims => claims["iss"] = "https://keycloak.test/realms/autre"),
                ["autre audience"] = KeycloakTestTokens.Create(subject, email, claims => claims["aud"] = "account"),
                ["sans signature"] = KeycloakTestTokens.CreateUnsigned(subject, email),
                ["HS256 avec la clé publique"] = KeycloakTestTokens.CreateSignedWithPublicKeyAsSecret(subject, email),
                ["clé inconnue"] = KeycloakTestTokens.Create(subject, email, key: KeycloakTestTokens.UnknownKey),
                ["jeton d'identité"] = KeycloakTestTokens.Create(subject, email, claims => claims["typ"] = "ID"),
                ["jeton de rafraîchissement"] = KeycloakTestTokens.Create(subject, email, claims => claims["typ"] = "Refresh"),
                ["client inconnu"] = KeycloakTestTokens.Create(subject, email, claims => claims["azp"] = "account-console"),
                ["sans client"] = KeycloakTestTokens.Create(subject, email, claims => claims["azp"] = null),
                ["sans auth_time"] = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = null),
                ["auth_time dans le futur"] = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(5))),
                ["auth_time illisible"] = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = "hier"),
                ["sub qui n'est pas un identifiant"] = KeycloakTestTokens.Create(subject, email, claims => claims["sub"] = "admin"),
                ["sans sub"] = KeycloakTestTokens.Create(subject, email, claims => claims["sub"] = null)
            };

            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, KeycloakTestTokens.Create(subject, email))).StatusCode);
            var multipleAudiences = KeycloakTestTokens.Create(subject, email, claims => claims["aud"] = TwoAudiences);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, multipleAudiences)).StatusCode);

            foreach (var (flaw, token) in refusedTokens)
            {
                var response = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, token);
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, flaw + " : " + response.StatusCode);
                Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().ToString());
                await AssertProblemTitleAsync(response, HttpStatusCode.Unauthorized, UserSessionAuthenticationHandlerTitle);
            }

            var empty = await SendRawAuthorizationAsync(client, "Bearer ");
            Assert.Equal(HttpStatusCode.Unauthorized, empty.StatusCode);
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Sans « Keycloak:Issuer », l'API ne connaît aucune clé : même un jeton bien fait est refusé, et elle n'appelle aucun serveur.
    [Fact]
    public async Task WithoutKeycloakSettingsEveryTokenIsRefused()
    {
        using var api = new ApiFactoryWithRealDatabase();
        var client = api.CreateClient();

        var response = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, KeycloakTestTokens.Create(Guid.NewGuid(), CreateUniqueEmail("sans-keycloak")));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Sans profil, seule sa création passe (403 « profileRequired » partout ailleurs) ; elle demande les deux cases des CGU, crée
    // le profil avec ses 8 catégories, et rend ensuite le même profil.
    [Fact]
    public async Task ProfileIsCreatedOnceAfterTheTerms()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("profil-keycloak");
        var token = KeycloakTestTokens.Create(subject, email.ToUpperInvariant());

        try
        {
            foreach (var (method, path) in new[] { (HttpMethod.Get, ProfileEndpoint), (HttpMethod.Get, CategoriesEndpoint), (HttpMethod.Get, "/api/support-requests") })
            {
                var refused = await SendAsync(client, method, path, token);
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                Assert.Equal(["profileRequired"], await ReadErrorKeysAsync(refused));
            }

            var withoutTerms = await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, new { acceptsTerms = false });
            Assert.Equal(HttpStatusCode.BadRequest, withoutTerms.StatusCode);
            Assert.Equal(["acceptsTerms", "confirmsAdult"], (await ReadErrorKeysAsync(withoutTerms)).Order());

            var created = await CreateProfileAsync(api, client, token);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            Assert.Equal(email, (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, token)).StatusCode);

            var categories = await (await SendAsync(client, HttpMethod.Get, CategoriesEndpoint, token)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(8, categories.GetArrayLength());

            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var profile = await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject);
            Assert.Equal((email, "2026-11"), (profile.Email, profile.TermsVersion?[..7]));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // 20 premières requêtes simultanées du même compte Keycloak ne créent qu'un profil, avec ses 8 catégories ; toutes le rendent.
    [Fact]
    public async Task SimultaneousFirstRequestsCreateOneProfile()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("profil-course");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => CreateProfileAsync(api, client, token)));

            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var profileIds = await databaseContext.Users.Where(row => row.KeycloakSubject == subject).Select(row => row.Id).ToListAsync();
            var profileId = Assert.Single(profileIds);
            Assert.Equal(8, await databaseContext.Categories.CountAsync(row => row.UserId == profileId));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Une adresse que Keycloak n'a pas confirmée, une adresse que les règles refusent, ou pas d'adresse du tout : aucun profil
    // n'est créé.
    [Fact]
    public async Task ProfileNeedsAConfirmedValidAddress()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var unconfirmedEmail = CreateUniqueEmail("adresse-non-confirmee");

        try
        {
            var unconfirmed = await CreateProfileAsync(api, client, KeycloakTestTokens.Create(Guid.NewGuid(), unconfirmedEmail, claims => claims["email_verified"] = false));
            Assert.Equal(HttpStatusCode.Forbidden, unconfirmed.StatusCode);

            var invalid = await CreateProfileAsync(api, client, KeycloakTestTokens.Create(Guid.NewGuid(), "pas-une-adresse"));
            Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);

            var withoutEmail = await CreateProfileAsync(api, client, KeycloakTestTokens.Create(Guid.NewGuid(), unconfirmedEmail, claims => claims["email"] = null));
            Assert.Equal(HttpStatusCode.Conflict, withoutEmail.StatusCode);

            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            Assert.False(await databaseContext.Users.AnyAsync(row => row.Email == unconfirmedEmail || row.Email == "pas-une-adresse"));
        }
        finally
        {
            await DeleteAccountAsync(unconfirmedEmail);
        }
    }

    // Deux comptes Keycloak ne voient ni ne touchent les données l'un de l'autre.
    [Fact]
    public async Task EachTokenOnlyReachesItsOwnProfile()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var firstEmail = CreateUniqueEmail("jeton-premier");
        var secondEmail = CreateUniqueEmail("jeton-second");
        var firstToken = KeycloakTestTokens.Create(Guid.NewGuid(), firstEmail);
        var secondToken = KeycloakTestTokens.Create(Guid.NewGuid(), secondEmail);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, firstToken)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, secondToken)).StatusCode);

            var created = await SendAsync(client, HttpMethod.Post, CategoriesEndpoint, firstToken, new { name = "Jardinage" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var categoryId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

            var secondCategories = await (await SendAsync(client, HttpMethod.Get, CategoriesEndpoint, secondToken)).Content.ReadAsStringAsync();
            Assert.DoesNotContain("Jardinage", secondCategories, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, HttpMethod.Delete, CategoriesEndpoint + "/" + categoryId, secondToken)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Delete, CategoriesEndpoint + "/" + categoryId, firstToken)).StatusCode);
        }
        finally
        {
            await DeleteAccountAsync(firstEmail);
            await DeleteAccountAsync(secondEmail);
        }
    }

    // L'API n'a ni session ni jeton anti-CSRF : aucune réponse ne pose de cookie, ni à la création du profil, ni à une lecture,
    // ni à une écriture, ni à un refus.
    [Fact]
    public async Task ApiNeverSetsACookie()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var email = CreateUniqueEmail("sans-cookie");
        var token = KeycloakTestTokens.Create(Guid.NewGuid(), email);

        try
        {
            var responses = new List<HttpResponseMessage>
            {
                await SendAsync(client, HttpMethod.Get, ProfileEndpoint, token),
                await CreateProfileAsync(api, client, token),
                await SendAsync(client, HttpMethod.Get, ProfileEndpoint, token),
                await SendAsync(client, HttpMethod.Post, CategoriesEndpoint, token, new { name = "Jardinage" }),
                await SendAsync(client, HttpMethod.Get, ProfileEndpoint, null),
                await SendAsync(client, HttpMethod.Get, ProfileEndpoint, KeycloakTestTokens.Create(Guid.NewGuid(), email, key: KeycloakTestTokens.UnknownKey))
            };

            Assert.Equal(
                [HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized],
                responses.Select(response => response.StatusCode));
            Assert.All(responses, response => Assert.False(response.Headers.Contains("Set-Cookie")));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Pendant une demande de suppression, un jeton né d'une connexion d'avant la demande est refusé, avec la clé qui demande une
    // nouvelle connexion ; un jeton né d'une connexion plus récente passe, annule la demande et fait partir l'e-mail qui le dit.
    [Fact]
    public async Task OnlyALoginAfterTheDeletionRequestCancelsIt()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("suppression-jeton");
        var now = DateTimeOffset.UtcNow;

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                var requestedAt = now.AddSeconds(-30).UtcDateTime;
                await databaseContext.Database.ExecuteSqlAsync(
                    $"UPDATE utilisateur SET date_demande_suppression = {requestedAt} WHERE sujet_keycloak = {subject}");
            }

            var oldToken = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-1)));
            var refused = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, oldToken);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal(["reauthenticationRequired"], await ReadErrorKeysAsync(refused));

            var newToken = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddSeconds(-5)));
            var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendAsync(client, HttpMethod.Get, ProfileEndpoint, newToken)));
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));

            await using var checkContext = LocalTestDatabase.CreateDatabaseContext();
            var profile = await checkContext.Users.SingleAsync(row => row.KeycloakSubject == subject);
            Assert.Null(profile.DeletionRequestedAt);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, oldToken)).StatusCode);
            await WaitUntilAsync(() => api.EmailSender.CountSentEmailsTo(email) == 1);
            await Task.Delay(500);
            Assert.Equal(1, api.EmailSender.CountSentEmailsTo(email));
            Assert.False(await checkContext.EmailRequests.AnyAsync(row => row.UserId == profile.Id && row.Type == EmailRequestType.DeletionCancellation));
            Assert.Equal(1, await checkContext.SecurityEvents.CountAsync(row =>
                row.UserId == profile.Id && row.Type == SecurityEventType.DeletionCancellation && row.Result == SecurityEventResult.Success));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // --- Étape B3 : actions sensibles, effacement et lien du support pour un compte Keycloak

    // Le téléchargement des données demande une connexion à Keycloak de moins de 5 minutes, sans mot de passe dans la requête ;
    // une connexion plus ancienne reçoit la clé qui demande de se reconnecter.
    [Fact]
    public async Task ExportNeedsARecentKeycloakLogin()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("export-keycloak");
        var now = DateTimeOffset.UtcNow;

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);

            var old = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-6)));
            var refused = await SendAsync(client, HttpMethod.Post, "/api/account/export", old, new { });
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal(["reauthenticationRequired"], await ReadErrorKeysAsync(refused));

            var exported = await SendAsync(client, HttpMethod.Post, "/api/account/export", KeycloakTestTokens.Create(subject, email), new { });
            Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
            Assert.Equal(email, (await exported.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("profile").GetProperty("email").GetString());
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // La demande de suppression demande aussi une connexion récente ; elle ferme les sessions Keycloak du compte, et le jeton
    // de la demande, né d'une connexion d'avant, ne sert plus. Une panne de Keycloak ne bloque pas la demande.
    [Fact]
    public async Task DeletionNeedsARecentLoginAndClosesKeycloakSessions()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var otherSubject = Guid.NewGuid();
        var email = CreateUniqueEmail("suppression-keycloak");
        var otherEmail = CreateUniqueEmail("suppression-keycloak-panne");
        var now = DateTimeOffset.UtcNow;

        try
        {
            var token = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddSeconds(-20)));
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            var old = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddMinutes(-6)));
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Post, "/api/account/delete", old, new { })).StatusCode);
            Assert.Empty(api.Keycloak.LoggedOut);

            var requested = await SendAsync(client, HttpMethod.Post, "/api/account/delete", token, new { });
            Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
            Assert.Equal([subject], api.Keycloak.LoggedOut);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.NotNull((await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).DeletionRequestedAt);
            }

            var afterRequest = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, token);
            Assert.Equal(["reauthenticationRequired"], await ReadErrorKeysAsync(afterRequest));

            var otherToken = KeycloakTestTokens.Create(otherSubject, otherEmail);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, otherToken)).StatusCode);
            api.Keycloak.IsDown = true;
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, "/api/account/delete", otherToken, new { })).StatusCode);
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteAccountAsync(otherEmail);
            await DeleteQueuedEmailsToAsync(email);
            await DeleteQueuedEmailsToAsync(otherEmail);
        }
    }

    // L'effacement d'un compte Keycloak efface d'abord son identité chez Keycloak ; si Keycloak ne répond pas, la base garde le
    // compte, et le passage suivant réessaie.
    [Fact]
    public async Task ErasureDeletesTheKeycloakIdentityFirst()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("effacement-keycloak");

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            Guid userId;
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                var requestedAt = DateTime.UtcNow.AddDays(-31);
                await databaseContext.Database.ExecuteSqlAsync($"UPDATE utilisateur SET date_demande_suppression = {requestedAt} WHERE sujet_keycloak = {subject}");
                userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
            }

            api.Keycloak.IsDown = true;
            using (var scope = api.Services.CreateScope())
            {
                var erasure = scope.ServiceProvider.GetRequiredService<AccountErasureService>();
                await Assert.ThrowsAsync<KeycloakUnavailableException>(() => erasure.EraseAsync(userId));
            }

            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.True(await databaseContext.Users.AnyAsync(row => row.Id == userId));
            }

            api.Keycloak.IsDown = false;
            using (var scope = api.Services.CreateScope())
            {
                Assert.True(await scope.ServiceProvider.GetRequiredService<AccountErasureService>().EraseAsync(userId));
            }

            Assert.Equal([subject], api.Keycloak.Deleted);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.False(await databaseContext.Users.AnyAsync(row => row.Id == userId));
            }
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // Un compte Keycloak n'est effacé qu'une minute après ses 30 jours : avant, la tâche le laisse, chez Keycloak comme en base,
    // pour qu'une requête commencée juste avant l'échéance finisse d'annuler la demande ; le passage suivant l'efface.
    [Fact]
    public async Task KeycloakErasureWaitsAMinuteAfterTheDeadline()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("effacement-marge");

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            await SetDeletionRequestedAtAsync(subject, DateTime.UtcNow - AccountDeletionRules.ErasureDelay - TimeSpan.FromSeconds(30));
            Guid userId;
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
            }

            using (var scope = api.Services.CreateScope())
            {
                var erasure = scope.ServiceProvider.GetRequiredService<AccountErasureService>();
                Assert.Contains(userId, await erasure.FindAccountsToEraseAsync());
                Assert.False(await erasure.EraseAsync(userId));
            }

            Assert.Empty(api.Keycloak.Deleted);
            Assert.NotNull(await ReadDeletionRequestedAtAsync(subject));

            await SetDeletionRequestedAtAsync(subject, DateTime.UtcNow - AccountDeletionRules.ErasureDelay - AccountErasureService.KeycloakMargin - TimeSpan.FromSeconds(5));
            using (var scope = api.Services.CreateScope())
            {
                Assert.True(await scope.ServiceProvider.GetRequiredService<AccountErasureService>().EraseAsync(userId));
            }

            Assert.Equal([subject], api.Keycloak.Deleted);
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // Une minute avant les 30 jours, une connexion récente annule encore la demande. Passé les 30 jours, aucun jeton ne l'annule,
    // même né d'une connexion plus récente : il reçoit la clé « accountBeingErased », y compris entre l'effacement chez Keycloak
    // et celui de la base. Après l'effacement, ce jeton encore valable ne recrée pas de profil vide.
    [Fact]
    public async Task ADueDeletionIsNeitherCancelledNorRecreatedByAToken()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("suppression-echue");
        var now = DateTimeOffset.UtcNow;
        var recentToken = KeycloakTestTokens.Create(subject, email);
        var oldToken = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(now.AddDays(-31)));

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, recentToken)).StatusCode);
            await SetDeletionRequestedAtAsync(subject, now.UtcDateTime - AccountDeletionRules.ErasureDelay + TimeSpan.FromMinutes(1));
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, recentToken)).StatusCode);
            Assert.Null(await ReadDeletionRequestedAtAsync(subject));

            await SetDeletionRequestedAtAsync(subject, now.UtcDateTime - AccountDeletionRules.ErasureDelay - TimeSpan.FromMinutes(1));
            foreach (var token in new[] { recentToken, oldToken })
            {
                var refused = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, token);
                Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
                Assert.Equal(["accountBeingErased"], await ReadErrorKeysAsync(refused));
            }

            await api.Keycloak.DeleteAsync(subject);
            var duringErasure = await SendAsync(client, HttpMethod.Post, ProfileEndpoint, recentToken, new { acceptsTerms = true, confirmsAdult = true });
            Assert.Equal(["accountBeingErased"], await ReadErrorKeysAsync(duringErasure));
            Assert.NotNull(await ReadDeletionRequestedAtAsync(subject));

            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                var userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
                using var scope = api.Services.CreateScope();
                var erasure = scope.ServiceProvider.GetRequiredService<AccountErasureService>();
                Assert.Contains(userId, await erasure.FindAccountsToEraseAsync());
                Assert.True(await erasure.EraseAsync(userId));
            }

            var withoutProfile = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, recentToken);
            Assert.Equal(["profileRequired"], await ReadErrorKeysAsync(withoutProfile));
            var recreated = await SendAsync(client, HttpMethod.Post, ProfileEndpoint, recentToken, new { acceptsTerms = true, confirmsAdult = true });
            await AssertProblemTitleAsync(recreated, HttpStatusCode.Unauthorized, UserSessionAuthenticationHandlerTitle);
            await using var checkContext = LocalTestDatabase.CreateDatabaseContext();
            Assert.False(await checkContext.Users.AnyAsync(row => row.KeycloakSubject == subject || row.Email == email));
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // La création d'un profil demande à Keycloak si le compte existe encore : un compte absent reçoit 401, une panne de Keycloak
    // 503, et aucun profil ne naît. Un profil qui existe déjà se rend sans demander à Keycloak, même en panne.
    [Fact]
    public async Task ProfileCreationChecksTheAccountAtKeycloak()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("profil-sans-keycloak");
        var token = KeycloakTestTokens.Create(subject, email);
        var terms = new { acceptsTerms = true, confirmsAdult = true };

        try
        {
            var missing = await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, terms);
            await AssertProblemTitleAsync(missing, HttpStatusCode.Unauthorized, UserSessionAuthenticationHandlerTitle);

            api.Keycloak.Add(subject, email);
            api.Keycloak.IsDown = true;
            var outage = await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, terms);
            await AssertProblemTitleAsync(outage, HttpStatusCode.ServiceUnavailable, ErrorMessages.IdentityServiceUnavailable);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.False(await databaseContext.Users.AnyAsync(row => row.KeycloakSubject == subject));
            }

            api.Keycloak.IsDown = false;
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, terms)).StatusCode);
            api.Keycloak.IsDown = true;
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, terms)).StatusCode);
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // Le lien du support d'un compte Keycloak demande le mot de passe, vérifié par Keycloak : 4 mauvais mots de passe sont refusés,
    // le 5e annule le lien ; un nouveau lien et le bon mot de passe retirent la double authentification et ferment les sessions.
    [Fact]
    public async Task SupportLinkOfAKeycloakAccountChecksThePasswordAtKeycloak()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("lien-keycloak");

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            var keycloakAccount = api.Keycloak.Add(subject, email);
            keycloakAccount.IsTwoFactorEnabled = true;

            var firstLink = await SendSupportLinkAsync(api, subject, email, 1);
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                var wrong = await client.PostAsJsonAsync("/api/account/disable-two-factor", new { token = firstLink, password = "Mauvais-Mot-De-Passe-1" });
                Assert.Equal(["password"], await ReadErrorKeysAsync(wrong));
            }

            var cancelled = await client.PostAsJsonAsync("/api/account/disable-two-factor", new { token = firstLink, password = "Mauvais-Mot-De-Passe-1" });
            Assert.Equal(["token"], await ReadErrorKeysAsync(cancelled));
            var afterCancel = await client.PostAsJsonAsync("/api/account/disable-two-factor", new { token = firstLink, password = keycloakAccount.Password });
            Assert.Equal(["token"], await ReadErrorKeysAsync(afterCancel));
            Assert.True(keycloakAccount.IsTwoFactorEnabled);

            var secondLink = await SendSupportLinkAsync(api, subject, email, 2);
            var deactivated = await client.PostAsJsonAsync("/api/account/disable-two-factor", new { token = secondLink, password = keycloakAccount.Password });
            Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
            Assert.False(keycloakAccount.IsTwoFactorEnabled);
            Assert.Equal([subject], api.Keycloak.TwoFactorRemoved);
            Assert.Contains(subject, api.Keycloak.LoggedOut);
            Assert.Equal(["token"], await ReadErrorKeysAsync(await client.PostAsJsonAsync("/api/account/disable-two-factor", new { token = secondLink, password = keycloakAccount.Password })));
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // Le lien du support d'un compte Keycloak suit l'état lu chez Keycloak au moment où il sert. Ces cas le refusent sans compter
    // d'essai ni demander le mot de passe à Keycloak :
    // - un mot de passe changé depuis moins de 7 jours, ou de date inconnue ;
    // - une double authentification déjà retirée.
    // Une panne de Keycloak répond 503, sans compter d'essai non plus : le lien garde ensuite ses 5 essais.
    [Fact]
    public async Task SupportLinkOfAKeycloakAccountFollowsTheStateAtKeycloak()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("lien-etat-keycloak");

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            var keycloakAccount = api.Keycloak.Add(subject, email);
            keycloakAccount.IsTwoFactorEnabled = true;
            var link = await SendSupportLinkAsync(api, subject, email, 1);
            var rightPassword = new { token = link, password = keycloakAccount.Password };
            var wrongPassword = new { token = link, password = "Mauvais-Mot-De-Passe-1" };

            keycloakAccount.PasswordSetAt = DateTime.UtcNow.AddDays(-6);
            var recentPassword = await client.PostAsJsonAsync("/api/account/disable-two-factor", rightPassword);
            Assert.Equal(ErrorMessages.TwoFactorLinkAfterPasswordChange, await ReadFieldErrorAsync(recentPassword, "token"));

            keycloakAccount.PasswordSetAt = null;
            var unknownDate = await client.PostAsJsonAsync("/api/account/disable-two-factor", rightPassword);
            Assert.Equal(ErrorMessages.TwoFactorLinkAfterPasswordChange, await ReadFieldErrorAsync(unknownDate, "token"));

            keycloakAccount.PasswordSetAt = DateTime.UtcNow.AddDays(-8);
            keycloakAccount.IsTwoFactorEnabled = false;
            var withoutTwoFactor = await client.PostAsJsonAsync("/api/account/disable-two-factor", rightPassword);
            Assert.Equal(ErrorMessages.TwoFactorLinkNoLongerValid, await ReadFieldErrorAsync(withoutTwoFactor, "token"));

            keycloakAccount.IsTwoFactorEnabled = true;
            api.Keycloak.IsDown = true;
            var outage = await client.PostAsJsonAsync("/api/account/disable-two-factor", rightPassword);
            await AssertProblemTitleAsync(outage, HttpStatusCode.ServiceUnavailable, ErrorMessages.IdentityServiceUnavailable);
            api.Keycloak.IsDown = false;

            Assert.Empty(api.Keycloak.PasswordChecks);
            Assert.Empty(api.Keycloak.TwoFactorRemoved);
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                Assert.Equal(["password"], await ReadErrorKeysAsync(await client.PostAsJsonAsync("/api/account/disable-two-factor", wrongPassword)));
            }

            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/account/disable-two-factor", rightPassword)).StatusCode);
            Assert.False(keycloakAccount.IsTwoFactorEnabled);
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // Met en file le lien du support de ce compte, comme l'administrateur, puis le lit dans l'e-mail parti.
    private static async Task<string> SendSupportLinkAsync(ApiFactoryWithKeycloakTokens api, Guid subject, string email, int linkNumber)
    {
        using (var scope = api.Services.CreateScope())
        {
            var databaseContext = scope.ServiceProvider.GetRequiredService<WalletFlowDatabaseContext>();
            var userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
            scope.ServiceProvider.GetRequiredService<IEmailRequestRepository>().PrepareRequest(EmailRequest.ForTwoFactorDeactivationLink(userId, DateTime.UtcNow));
            Assert.True(await scope.ServiceProvider.GetRequiredService<IDatabaseUnitOfWork>().TrySaveChangesAsync());
        }

        await WaitUntilAsync(() => api.EmailSender.CountSentEmailsTo(email) == linkNumber);
        var linkEmail = api.EmailSender.SentEmails.Where(sentEmail => sentEmail.RecipientAddress == email).Last();
        return ReadLinkToken(linkEmail.Body);
    }

    private const string UserSessionAuthenticationHandlerTitle = "Connecte-toi pour continuer.";

    // Keycloak peut viser plusieurs audiences dans un même jeton : celle de l'API suffit.
    private static readonly string[] TwoAudiences = ["walletflow-api", "account"];

    // Envoie GET api/account/profile avec cet en-tête Authorization écrit tel quel.
    private static async Task<HttpResponseMessage> SendRawAuthorizationAsync(HttpClient client, string authorization)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ProfileEndpoint);
        request.Headers.TryAddWithoutValidation("Authorization", authorization);

        return await client.SendAsync(request);
    }
}
