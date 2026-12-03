using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Emails;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.EndToEnd.KeycloakJourneySteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Attaque les appareils et les alertes de sécurité des comptes Keycloak (étape B4, stratégie §5.8), sur la vraie base de test :
// une installation enregistrée exigée à chaque requête, l'alerte « nouvel appareil », la copie de l'adresse qui suit Keycloak avec
// l'avis à l'ancienne adresse, la mise à jour de nuit, et l'alerte de chaque connexion par code de secours.
[Collection(RealDatabaseCollection.Name)]
public class KeycloakSecurityAlertsJourneyTests
{
    private const string NewDeviceSubject = "Nouvelle connexion à ton compte WalletFlow";
    private const string EmailChangedSubject = "L'adresse e-mail de ton compte WalletFlow a changé";
    private const string BackupCodeSubject = "Un code de secours de ton compte WalletFlow a servi";

    // --- Installations

    // Une requête sans installation, avec une installation inconnue, illisible, nulle ou donnée deux fois est refusée (403,
    // « installationRequired ») ; seules la création du profil et l'enregistrement passent. La toute première installation
    // n'envoie pas d'alerte, la deuxième en envoie une, une seule fois. Une installation d'un compte ne sert pas à un autre.
    [Fact]
    public async Task EveryRequestNeedsARegisteredInstallation()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("installation");
        var otherEmail = CreateUniqueEmail("installation-autre");
        var token = KeycloakTestTokens.Create(subject, email);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        try
        {
            api.Keycloak.Add(subject, email);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, new { acceptsTerms = true, confirmsAdult = true })).StatusCode);

            foreach (var installations in new[] { Array.Empty<string>(), [first.ToString()], ["pas-un-uuid"], [Guid.Empty.ToString()], [first.ToString(), first.ToString()] })
            {
                var refused = await SendWithInstallationAsync(client, HttpMethod.Get, CategoriesEndpoint, token, installations);
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                Assert.Equal(["installationRequired"], await ReadErrorKeysAsync(refused));
            }

            foreach (var badId in new[] { "pas-un-uuid", Guid.Empty.ToString(), "{" + first + "}" })
            {
                var refused = await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + Uri.EscapeDataString(badId), token);
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
                Assert.Equal(["installationId"], await ReadErrorKeysAsync(refused));
            }

            Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + first, token)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendWithInstallationAsync(client, HttpMethod.Get, CategoriesEndpoint, token, first.ToString())).StatusCode);
            await Task.Delay(500);
            Assert.Empty(api.EmailSender.FindSentEmailsTo(email, NewDeviceSubject));

            Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + second, token, first.ToString())).StatusCode);
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, NewDeviceSubject).Count == 1);
            Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + second, token, second.ToString())).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendWithInstallationAsync(client, HttpMethod.Get, CategoriesEndpoint, token, second.ToString())).StatusCode);
            await Task.Delay(500);
            Assert.Single(api.EmailSender.FindSentEmailsTo(email, NewDeviceSubject));

            var otherToken = KeycloakTestTokens.Create(Guid.NewGuid(), otherEmail);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, otherToken)).StatusCode);
            var borrowed = await SendWithInstallationAsync(client, HttpMethod.Get, CategoriesEndpoint, otherToken, first.ToString());
            Assert.Equal(["installationRequired"], await ReadErrorKeysAsync(borrowed));
            Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + first, otherToken)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendWithInstallationAsync(client, HttpMethod.Get, CategoriesEndpoint, otherToken, first.ToString())).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendWithInstallationAsync(client, HttpMethod.Get, CategoriesEndpoint, token, first.ToString())).StatusCode);
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteAccountAsync(otherEmail);
        }
    }

    // Un compte garde 20 installations : la 21e fait oublier la moins récemment utilisée, qui doit alors se réenregistrer. Chaque
    // nouvelle installation envoie son alerte. L'enregistrement est limité à 30 par heure et par compte (429 ensuite).
    [Fact]
    public async Task TwentyInstallationsAtMostAndThirtyRegistrationsPerHour()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("installations-20");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
            for (var number = 1; number <= 20; number++)
            {
                Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + Guid.NewGuid(), token)).StatusCode);
            }

            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, NewDeviceSubject).Count == 20);
            var forgotten = await SendAsync(client, HttpMethod.Get, CategoriesEndpoint, token);
            Assert.Equal(["installationRequired"], await ReadErrorKeysAsync(forgotten));
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                var userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
                Assert.Equal(20, await databaseContext.Devices.CountAsync(row => row.UserId == userId));
            }

            for (var number = 22; number <= 30; number++)
            {
                Assert.Equal(HttpStatusCode.NoContent, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + Guid.NewGuid(), token)).StatusCode);
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, (await SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + Guid.NewGuid(), token)).StatusCode);
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // Cinq installations enregistrées en même temps sur un compte neuf : une seule est la toute première, les quatre autres
    // envoient l'alerte. Dix enregistrements simultanés de la même installation n'en gardent qu'une, sans erreur ni alerte de plus.
    [Fact]
    public async Task SimultaneousRegistrationsAgreeOnTheFirstInstallation()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("installations-course");
        var token = KeycloakTestTokens.Create(subject, email);

        try
        {
            api.Keycloak.Add(subject, email);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, new { acceptsTerms = true, confirmsAdult = true })).StatusCode);

            var firstWave = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
                SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + Guid.NewGuid(), token)));
            Assert.All(firstWave, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, NewDeviceSubject).Count == 4);

            var same = Guid.NewGuid();
            var secondWave = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
                SendWithInstallationAsync(client, HttpMethod.Put, DevicesEndpoint + same, token)));
            Assert.All(secondWave, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, NewDeviceSubject).Count == 5);
            await Task.Delay(500);
            Assert.Equal(5, api.EmailSender.FindSentEmailsTo(email, NewDeviceSubject).Count);

            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
            Assert.Equal(6, await databaseContext.Devices.CountAsync(row => row.UserId == userId));
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // --- Copie de l'adresse (D9)

    // Un jeton qui montre une nouvelle adresse confirmée la recopie : l'ancienne est prévenue une fois, même par dix requêtes
    // simultanées, le journal le note, et les liens partis vers elle ne marchent plus. Une adresse pas confirmée ou refusée par
    // les règles de l'API laisse la copie.
    [Fact]
    public async Task TheEmailCopyFollowsKeycloak()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var emails = Enumerable.Range(1, 3).Select(number => CreateUniqueEmail("copie-" + number)).ToList();

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, emails[0]))).StatusCode);
            Guid userId;
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                userId = (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id;
                await databaseContext.Database.ExecuteSqlAsync($"""
                    INSERT INTO jeton (type_jeton, empreinte_jeton, date_expiration_jeton, id_utilisateur)
                    VALUES ('desactivation_double_auth', {new string('a', 48) + Guid.NewGuid().ToString("N")[..16]}, now() + interval '1 day', {userId})
                    """);
            }

            var changed = await SendAsync(client, HttpMethod.Get, ProfileEndpoint, KeycloakTestTokens.Create(subject, emails[1]));
            Assert.Equal(emails[1], (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(emails[0], EmailChangedSubject).Count == 1);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.False(await databaseContext.EmailTokens.AnyAsync(row => row.UserId == userId));
                Assert.Equal(1, await databaseContext.SecurityEvents.CountAsync(row => row.UserId == userId && row.Type == SecurityEventType.EmailChange));
            }

            var third = KeycloakTestTokens.Create(subject, emails[2]);
            var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => SendAsync(client, HttpMethod.Get, ProfileEndpoint, third)));
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(emails[1], EmailChangedSubject).Count == 1);

            var unconfirmed = KeycloakTestTokens.Create(subject, CreateUniqueEmail("copie-non-confirmee"), claims => claims["email_verified"] = false);
            var invalid = KeycloakTestTokens.Create(subject, "pas-une-adresse");
            foreach (var kept in new[] { unconfirmed, invalid })
            {
                Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, kept)).StatusCode);
            }

            await Task.Delay(500);
            Assert.Single(api.EmailSender.FindSentEmailsTo(emails[1], EmailChangedSubject));
            await using var checkContext = LocalTestDatabase.CreateDatabaseContext();
            Assert.Equal(emails[2], (await checkContext.Users.SingleAsync(row => row.Id == userId)).Email);
            Assert.Equal(2, await checkContext.SecurityEvents.CountAsync(row => row.UserId == userId && row.Type == SecurityEventType.EmailChange));
        }
        finally
        {
            foreach (var email in emails)
            {
                await DeleteAccountAsync(email);
                await DeleteQueuedEmailsToAsync(email);
            }
        }
    }

    // Deux comptes Keycloak qui échangent leurs adresses gardent chacun l'accès, et leurs copies suivent. La copie périmée d'un
    // autre profil ne bloque pas la création d'un nouveau profil (D9).
    [Fact]
    public async Task SwappedAddressesAndStaleCopiesBlockNoOne()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var firstSubject = Guid.NewGuid();
        var secondSubject = Guid.NewGuid();
        var newcomerSubject = Guid.NewGuid();
        var x = CreateUniqueEmail("echange-x");
        var y = CreateUniqueEmail("echange-y");

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(firstSubject, x))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(secondSubject, y))).StatusCode);

            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, KeycloakTestTokens.Create(firstSubject, y))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, ProfileEndpoint, KeycloakTestTokens.Create(secondSubject, x))).StatusCode);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.Equal(y, (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == firstSubject)).Email);
                Assert.Equal(x, (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == secondSubject)).Email);
            }

            // Le premier compte prend une nouvelle adresse chez Keycloak sans rouvrir l'application : sa copie garde « y ». Un
            // nouveau compte Keycloak qui reçoit « y » crée quand même son profil.
            var newcomer = KeycloakTestTokens.Create(newcomerSubject, y);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, newcomer)).StatusCode);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.Equal(2, await databaseContext.Users.CountAsync(row => row.Email == y));
            }
        }
        finally
        {
            await DeleteAccountAsync(x);
            await DeleteAccountAsync(y);
            await DeleteQueuedEmailsToAsync(x);
            await DeleteQueuedEmailsToAsync(y);
        }
    }

    // La tâche de nuit recopie l'adresse confirmée de chaque compte qui ne rouvre pas l'application, page après page, et prévient
    // l'ancienne une fois ; une adresse pas encore confirmée attend. Un second passage ne change rien. Keycloak en panne : rien.
    [Fact]
    public async Task NightPassCopiesTheAddressesOfAbsentAccounts()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        // Le faux Keycloak range ses comptes par identifiant : celui-ci arrive dans la dernière page.
        var movedSubject = new Guid("ffffffff-ffff-ffff-ffff-" + Guid.NewGuid().ToString("N")[..12]);
        var waitingSubject = Guid.NewGuid();
        var moved = CreateUniqueEmail("nuit-ancienne");
        var movedTo = CreateUniqueEmail("nuit-nouvelle");
        var waiting = CreateUniqueEmail("nuit-attente");

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(movedSubject, moved))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(waitingSubject, waiting))).StatusCode);
            for (var number = 0; number < 450; number++)
            {
                api.Keycloak.Add(Guid.NewGuid(), CreateUniqueEmail("nuit-sans-profil"));
            }

            api.Keycloak.Get(movedSubject)!.Email = movedTo;
            var waitingAccount = api.Keycloak.Get(waitingSubject)!;
            waitingAccount.Email = CreateUniqueEmail("nuit-pas-confirmee");
            waitingAccount.IsEmailConfirmed = false;

            Assert.Equal(1, (await ReconcileAsync(api)).CopiedEmails);
            Assert.Equal(0, (await ReconcileAsync(api)).CopiedEmails);
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(moved, EmailChangedSubject).Count == 1);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.Equal(movedTo, (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == movedSubject)).Email);
                Assert.Equal(waiting, (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == waitingSubject)).Email);
            }

            api.Keycloak.IsDown = true;
            await Assert.ThrowsAsync<KeycloakUnavailableException>(() => ReconcileAsync(api));
        }
        finally
        {
            await DeleteAccountAsync(movedTo);
            await DeleteAccountAsync(waiting);
            await DeleteQueuedEmailsToAsync(moved);
        }
    }

    // --- Codes de secours (D7)

    // Chaque connexion par code de secours envoie son alerte une seule fois : un second passage, une connexion plus ancienne ou
    // deux passages simultanés n'en ajoutent pas. Une connexion d'un compte sans profil n'en envoie pas.
    [Fact]
    public async Task EachBackupCodeLoginIsSignalledOnce()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var client = api.CreateClient();
        var subject = Guid.NewGuid();
        var email = CreateUniqueEmail("code-secours");
        var now = DateTime.UtcNow;

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(subject, email))).StatusCode);
            var firstLogin = new DateTime(now.AddMinutes(-10).Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
            api.Keycloak.RecoveryCodeLogins.Enqueue(new KeycloakRecoveryCodeLogin { Subject = subject, At = firstLogin });
            api.Keycloak.RecoveryCodeLogins.Enqueue(new KeycloakRecoveryCodeLogin { Subject = Guid.NewGuid(), At = firstLogin });

            Assert.Equal(1, await SendBackupCodeAlertsAsync(api, now.AddHours(-1)));
            Assert.Equal(0, await SendBackupCodeAlertsAsync(api, now.AddHours(-1)));
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, BackupCodeSubject).Count == 1);
            // L'e-mail donne le moment de la connexion, pas celui du passage qui la lit.
            Assert.Contains(FrenchDates.WriteMoment(UsersCalendar.ConvertToUsersTime(firstLogin)), api.EmailSender.FindSentEmailsTo(email, BackupCodeSubject)[0].Body);
            await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
            {
                Assert.Equal(firstLogin, (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).LastBackupCodeAlertAt);
            }

            api.Keycloak.RecoveryCodeLogins.Enqueue(new KeycloakRecoveryCodeLogin { Subject = subject, At = firstLogin.AddMinutes(-5) });
            Assert.Equal(0, await SendBackupCodeAlertsAsync(api, now.AddHours(-1)));

            api.Keycloak.RecoveryCodeLogins.Enqueue(new KeycloakRecoveryCodeLogin { Subject = subject, At = firstLogin.AddMinutes(5) });
            var simultaneous = await Task.WhenAll(SendBackupCodeAlertsAsync(api, now.AddHours(-1)), SendBackupCodeAlertsAsync(api, now.AddHours(-1)));
            Assert.Equal(1, simultaneous.Sum());
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, BackupCodeSubject).Count == 2);
            await Task.Delay(500);
            Assert.Equal(2, api.EmailSender.FindSentEmailsTo(email, BackupCodeSubject).Count);

            api.Keycloak.IsDown = true;
            await Assert.ThrowsAsync<KeycloakUnavailableException>(() => SendBackupCodeAlertsAsync(api, now.AddHours(-1)));
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }

    // Lance un passage de la tâche de nuit avec Keycloak, dans sa propre portée.
    private static async Task<KeycloakReconciliationResult> ReconcileAsync(ApiFactoryWithKeycloakTokens api)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<KeycloakReconciliationService>().ReconcileAsync();
    }

    // Lance un passage des alertes de code de secours depuis cette date, dans sa propre portée.
    private static async Task<int> SendBackupCodeAlertsAsync(ApiFactoryWithKeycloakTokens api, DateTime since)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BackupCodeAlertService>().SendAlertsAsync(since);
    }
}
