using System.Net;
using WalletFlow.Application.Persistence;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Controllers;
using WalletFlow.Api.Filters;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.EndToEnd;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Api.KeycloakTokenLogin;
using static WalletFlow.Tests.Api.ApiTestValues;

namespace WalletFlow.Tests.Api;

// Vérifie les routes de l'administration (GR Admin, SS §4, §6 et §8) dans la vraie API, avec une fausse base et un faux Keycloak :
// elles sont réservées à l'administrateur qui a activé la double authentification, et chacune fait ce qu'elle dit.
public class AdministrationEndpointTests
{
    private const string OtherEmail = "autre@exemple.test";
    private const string SearchEndpoint = "/api/admin/accounts/search";

    // Un utilisateur connecté par un jeton de Keycloak, comme l'application : son client et son compte.
    private sealed record LoggedInUser(HttpClient Client, User Account);

    // Une requête d'administration : sa méthode, son adresse et son corps JSON s'il en a un.
    private sealed record AdminRequest(HttpMethod Method, string Address, object? Body);

    // Connecte l'administrateur par un jeton, avec la double authentification activée chez Keycloak.
    private static LoggedInUser LogInAdministrator(ApiFactoryWithFakes api)
    {
        var administrator = LogInWithToken(api, Email, UserRole.Administrator, withKeycloakTwoFactor: true);

        return new LoggedInUser(administrator.Client, administrator.Account);
    }

    // Connecte par un jeton un compte avec ce rôle, sans double authentification chez Keycloak.
    private static LoggedInUser LogInWithRole(ApiFactoryWithFakes api, UserRole role)
    {
        var user = LogInWithToken(api, OtherEmail, role);

        return new LoggedInUser(user.Client, user.Account);
    }

    // Garde un profil avec cette adresse, et son compte chez Keycloak : avec la double authentification si le test la demande, et
    // un mot de passe choisi il y a 30 jours.
    private static TokenUser AddAccount(ApiFactoryWithFakes api, string email, bool withTwoFactor = false)
    {
        var user = LogInWithToken(api, email, withKeycloakTwoFactor: withTwoFactor);
        api.Keycloak.Get(user.Subject)!.PasswordSetAt = api.Clock.GetUtcNow().UtcDateTime.AddDays(-30);

        return user;
    }

    // Toutes les requêtes d'administration, une par route, sur ces identifiants.
    private static List<AdminRequest> CreateOneRequestPerRoute(Guid accountId, Guid requestId)
    {
        return new List<AdminRequest>
        {
            new AdminRequest(HttpMethod.Post, "/api/admin/accounts/search", new { email = OtherEmail }),
            new AdminRequest(HttpMethod.Post, "/api/admin/accounts/" + accountId + "/unlock", null),
            new AdminRequest(HttpMethod.Post, "/api/admin/accounts/" + accountId + "/two-factor-link", null),
            new AdminRequest(HttpMethod.Get, "/api/admin/support-requests?status=sent", null),
            new AdminRequest(HttpMethod.Get, "/api/admin/support-requests/" + requestId, null),
            new AdminRequest(HttpMethod.Post, "/api/admin/support-requests/" + requestId + "/responses", new { content = "Réponse" }),
            new AdminRequest(HttpMethod.Post, "/api/admin/support-requests/" + requestId + "/resolve", null),
            new AdminRequest(HttpMethod.Get, "/api/admin/statistics", null)
        };
    }

    // Envoie cette requête depuis ce client.
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, AdminRequest request)
    {
        var message = new HttpRequestMessage(request.Method, request.Address);

        if (request.Body != null)
        {
            message.Content = JsonContent.Create(request.Body);
        }

        return await client.SendAsync(message);
    }

    private static async Task<HttpResponseMessage> SendAsync(LoggedInUser user, HttpMethod method, string address, object? body = null)
    {
        return await SendAsync(user.Client, new AdminRequest(method, address, body));
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    // Garde une demande de ce compte, ou d'un visiteur.
    private static SupportRequest AddRequest(ApiFactoryWithFakes api, User? author, SupportRequestStatus status = SupportRequestStatus.Sent)
    {
        var request = new SupportRequest
        {
            Message = "J'ai perdu mon téléphone.",
            ContactEmail = author == null ? "visiteur@exemple.test" : null,
            Status = status,
            SentAt = api.Clock.GetUtcNow().UtcDateTime.AddDays(-1),
            UserId = author?.Id
        };
        api.SupportRepository.SavedRequests.Add(request);

        return request;
    }

    // Compte les accès refusés notés au journal pour ce compte.
    private static int CountAccessDenied(ApiFactoryWithFakes api, User account)
    {
        return api.SecurityEventRepository.SavedSecurityEvents.Count(securityEvent =>
            securityEvent.Type == SecurityEventType.AccessDenied && securityEvent.UserId == account.Id);
    }

    // --- Accès

    // Chaque route sous api/admin porte le filtre qui la réserve à l'administrateur, après les contrôles du profil et de
    // l'installation : une nouvelle route ne peut pas l'oublier.
    [Fact]
    public void EveryAdministrationRouteIsReservedToTheAdministrator()
    {
        using var api = new ApiFactoryWithFakes();
        var routeProvider = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>();
        var administrationRoutes = routeProvider.ActionDescriptors.Items
            .Where(route => route.AttributeRouteInfo!.Template!.StartsWith("api/admin", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(9, administrationRoutes.Count);
        Assert.All(administrationRoutes, route => Assert.Contains(
            route.FilterDescriptors,
            filter => filter.Filter is ServiceFilterAttribute serviceFilter
                && serviceFilter.ServiceType == typeof(AdministratorOnlyFilter)
                && serviceFilter.Order == AdministratorOnlyFilter.OrderAfterInstallationCheck));
    }

    [Fact]
    public async Task AdministrationNeedsAToken()
    {
        using var api = new ApiFactoryWithFakes();

        var response = await api.CreateClient().GetAsync("/api/admin/statistics");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Un utilisateur qui n'est pas administrateur reçoit 403 sur chaque route, sans rien lire ni changer, et chaque essai est
    // noté au journal comme un accès refusé (SS §11).
    [Fact]
    public async Task UserWhoIsNotAdministratorIsRefusedEverywhereAndJournaled()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithRole(api, UserRole.User);
        var request = AddRequest(api, user.Account);
        var requests = CreateOneRequestPerRoute(user.Account.Id, request.Id);

        foreach (var adminRequest in requests)
        {
            var response = await SendAsync(user.Client, adminRequest);

            await AssertProblemTitleAsync(response, HttpStatusCode.Forbidden, ErrorMessages.AdministratorOnly);
        }

        Assert.Equal(requests.Count, CountAccessDenied(api, user.Account));
        Assert.Empty(api.SupportRepository.SavedResponses);
        Assert.Equal(SupportRequestStatus.Sent, request.Status);
        Assert.Empty(api.EmailRequests.SavedRequests);
        Assert.DoesNotContain(api.SecurityEventRepository.SavedSecurityEvents, securityEvent => securityEvent.Type == SecurityEventType.AdminAction);
    }

    // Un administrateur sans double authentification est invité à l'activer : ce n'est pas une tentative d'accès.
    [Fact]
    public async Task AdministratorWithoutTwoFactorIsAskedToActivateIt()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInWithRole(api, UserRole.Administrator);

        var response = await SendAsync(administrator, HttpMethod.Get, "/api/admin/statistics");

        await AssertProblemTitleAsync(response, HttpStatusCode.Forbidden, ErrorMessages.AdministratorTwoFactorRequired);
        Assert.Equal(0, CountAccessDenied(api, administrator.Account));
    }

    // Un jeton né d'une connexion plus ancienne que l'activation de la double authentification ne s'en est pas servi : chaque
    // route répond 401 avec la clé qui demande de se reconnecter, sans rien lire, changer ni noter. Un jeton qui ne dit pas quand
    // la connexion a eu lieu est refusé dès son authentification (401). Une connexion plus récente que l'activation passe.
    [Fact]
    public async Task LoginOlderThanTheTwoFactorMustLogInAgain()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInWithToken(api, Email, UserRole.Administrator, withKeycloakTwoFactor: true);
        var request = AddRequest(api, null);
        api.Keycloak.Get(administrator.Subject)!.TwoFactorEnabledAt = api.Clock.GetUtcNow().UtcDateTime.AddSeconds(-5);

        foreach (var adminRequest in CreateOneRequestPerRoute(administrator.Account.Id, request.Id))
        {
            var response = await SendAsync(administrator.Client, adminRequest);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(["reauthenticationRequired"], (await ReadJsonAsync(response)).GetProperty("errors").EnumerateObject().Select(error => error.Name).ToList());
        }

        Assert.Empty(api.SecurityEventRepository.SavedSecurityEvents);
        Assert.Empty(api.SupportRepository.SavedResponses);
        api.Keycloak.Get(administrator.Subject)!.TwoFactorEnabledAt = api.Clock.GetUtcNow().UtcDateTime.AddMinutes(-1);
        var statistics = new AdminRequest(HttpMethod.Get, "/api/admin/statistics", null);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(administrator.Client, statistics)).StatusCode);

        administrator.Client.DefaultRequestHeaders.Authorization = KeycloakTestTokens.AsHeader(
            KeycloakTestTokens.Create(administrator.Subject, administrator.Account.Email, claims => claims.Remove("auth_time")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(administrator.Client, statistics)).StatusCode);
        Assert.Empty(api.SecurityEventRepository.SavedSecurityEvents);
    }

    // --- Comptes

    // L'administrateur retrouve un compte par son adresse exacte, avec son état et sa double authentification ; une adresse
    // sans compte donne null. Ce sont des données personnelles : rien ne doit les garder en cache.
    [Fact]
    public async Task AdministratorFindsAnAccountByItsExactAddress()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var account = AddAccount(api, OtherEmail).Account;

        var found = await SendAsync(administrator, HttpMethod.Post, SearchEndpoint, new { email = "Autre@Exemple.test" });
        var missing = await SendAsync(administrator, HttpMethod.Post, SearchEndpoint, new { email = "autre@exemple.tes" });
        var malformed = await SendAsync(administrator, HttpMethod.Post, SearchEndpoint, new { email = "autre" });

        Assert.True(found.Headers.CacheControl?.NoStore);
        var foundAccount = (await ReadJsonAsync(found)).GetProperty("account");
        Assert.Equal(
            (account.Id, OtherEmail, "active", false),
            (foundAccount.GetProperty("id").GetGuid(), foundAccount.GetProperty("email").GetString(),
                foundAccount.GetProperty("state").GetString(), foundAccount.GetProperty("isTwoFactorEnabled").GetBoolean()));
        Assert.Equal(4, foundAccount.EnumerateObject().Count());
        Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(found)).GetProperty("signup").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(missing)).GetProperty("account").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(missing)).GetProperty("signup").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.True((await ReadJsonAsync(malformed)).GetProperty("errors").TryGetProperty("email", out _));
    }

    // L'état d'un compte porte son nom du site : actif, bloqué chez Keycloak, ou en suppression. Un profil n'est jamais « non
    // confirmé » : Keycloak confirme l'adresse avant sa création.
    [Theory]
    [InlineData("active")]
    [InlineData("locked")]
    [InlineData("beingDeleted")]
    public async Task SearchGivesTheStateOfTheAccountByItsName(string stateName)
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var user = AddAccount(api, OtherEmail);
        var now = api.Clock.GetUtcNow().UtcDateTime;

        switch (stateName)
        {
            case "locked":
                api.Keycloak.Get(user.Subject)!.IsLocked = true;
                break;
            case "beingDeleted":
                user.Account.RequestDeletion(now.AddDays(-1));
                break;
        }

        var found = await SendAsync(administrator, HttpMethod.Post, SearchEndpoint, new { email = OtherEmail });

        Assert.Equal(stateName, (await ReadJsonAsync(found)).GetProperty("account").GetProperty("state").GetString());
    }

    // Le déblocage lève le blocage chez Keycloak et répond avec le compte débloqué ; un compte qui n'est pas bloqué, ou inconnu,
    // est refusé.
    [Fact]
    public async Task AdministratorUnlocksALockedAccount()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var user = AddAccount(api, OtherEmail);
        api.Keycloak.Get(user.Subject)!.IsLocked = true;
        var account = user.Account;

        var unlocked = await SendAsync(administrator, HttpMethod.Post, "/api/admin/accounts/" + account.Id + "/unlock");
        var again = await SendAsync(administrator, HttpMethod.Post, "/api/admin/accounts/" + account.Id + "/unlock");
        var unknown = await SendAsync(administrator, HttpMethod.Post, "/api/admin/accounts/" + Guid.NewGuid() + "/unlock");

        Assert.Equal(HttpStatusCode.OK, unlocked.StatusCode);
        Assert.Equal("active", (await ReadJsonAsync(unlocked)).GetProperty("state").GetString());
        Assert.Equal([user.Subject], api.Keycloak.Unlocked);
        await AssertProblemTitleAsync(again, HttpStatusCode.Conflict, ErrorMessages.AccountNotLocked);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // Le lien qui désactive la double authentification entre dans la file pour un compte qui l'a activée chez Keycloak, et dont le
    // mot de passe Keycloak n'a pas changé depuis 7 jours ; sinon, il est refusé, et l'administrateur sait pourquoi.
    [Fact]
    public async Task AdministratorSendsTheTwoFactorLinkOnlyToAnAccountThatHasIt()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var withoutTwoFactor = AddAccount(api, OtherEmail).Account;
        var withTwoFactor = AddAccount(api, "perdu@exemple.test", withTwoFactor: true).Account;
        var recentUser = AddAccount(api, "recent@exemple.test", withTwoFactor: true);
        api.Keycloak.Get(recentUser.Subject)!.PasswordSetAt = api.Clock.GetUtcNow().UtcDateTime.AddDays(-1);
        var recentlyChanged = recentUser.Account;

        var sent = await SendAsync(administrator, HttpMethod.Post, "/api/admin/accounts/" + withTwoFactor.Id + "/two-factor-link");
        var refused = await SendAsync(administrator, HttpMethod.Post, "/api/admin/accounts/" + withoutTwoFactor.Id + "/two-factor-link");
        var tooRecent = await SendAsync(administrator, HttpMethod.Post, "/api/admin/accounts/" + recentlyChanged.Id + "/two-factor-link");

        Assert.Equal(AdministrationController.TwoFactorLinkSentMessage, (await ReadJsonAsync(sent)).GetProperty("message").GetString());
        await AssertProblemTitleAsync(refused, HttpStatusCode.Conflict, ErrorMessages.AccountTwoFactorNotEnabled);
        await AssertProblemTitleAsync(tooRecent, HttpStatusCode.Conflict, ErrorMessages.AccountPasswordChangedRecently);
        await WaitUntilAsync(() => api.EmailSender.CountSentEmailsTo("perdu@exemple.test") == 1);
        Assert.Contains("/disable-two-factor#token=", api.EmailSender.SentEmails.Single(email => email.RecipientAddress == "perdu@exemple.test").Body);
        Assert.Equal(0, api.EmailSender.CountSentEmailsTo(OtherEmail));
        Assert.Equal(0, api.EmailSender.CountSentEmailsTo("recent@exemple.test"));
    }

    // --- Demandes de support

    // L'administrateur liste les demandes envoyées, en lit une, y répond (201, « en cours », e-mail envoyé), puis la marque
    // résolue ; une seconde fois, elle l'est déjà. La liste et la demande sont des données personnelles : rien ne doit les
    // garder en cache.
    [Fact]
    public async Task AdministratorAnswersThenResolvesARequest()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var author = AddAccount(api, OtherEmail).Account;
        var request = AddRequest(api, author);
        AddRequest(api, null, SupportRequestStatus.Resolved);

        var listResponse = await SendAsync(administrator, HttpMethod.Get, "/api/admin/support-requests?status=sent");
        var readResponse = await SendAsync(administrator, HttpMethod.Get, "/api/admin/support-requests/" + request.Id);
        var list = await ReadJsonAsync(listResponse);
        var read = await ReadJsonAsync(readResponse);
        var answered = await SendAsync(administrator, HttpMethod.Post, "/api/admin/support-requests/" + request.Id + "/responses", new { content = "Voici la marche à suivre." });
        var resolved = await SendAsync(administrator, HttpMethod.Post, "/api/admin/support-requests/" + request.Id + "/resolve");
        var again = await SendAsync(administrator, HttpMethod.Post, "/api/admin/support-requests/" + request.Id + "/resolve");

        Assert.True(listResponse.Headers.CacheControl?.NoStore);
        Assert.True(readResponse.Headers.CacheControl?.NoStore);
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal((request.Id, "sent", OtherEmail, author.Id, 0),
            (item.GetProperty("id").GetGuid(), item.GetProperty("status").GetString(), item.GetProperty("replyAddress").GetString(),
                item.GetProperty("accountId").GetGuid(), item.GetProperty("responseCount").GetInt32()));
        Assert.Equal("J'ai perdu mon téléphone.", read.GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.Created, answered.StatusCode);
        var answeredJson = await ReadJsonAsync(answered);
        Assert.Equal("inProgress", answeredJson.GetProperty("status").GetString());
        Assert.Equal("Voici la marche à suivre.", answeredJson.GetProperty("responses")[0].GetProperty("content").GetString());
        await WaitUntilAsync(() => api.EmailSender.CountSentEmailsTo(OtherEmail) == 1);
        Assert.Contains("Voici la marche à suivre.", api.EmailSender.SentEmails.Single(email => email.RecipientAddress == OtherEmail).Body);
        Assert.Equal("resolved", (await ReadJsonAsync(resolved)).GetProperty("status").GetString());
        await AssertProblemTitleAsync(again, HttpStatusCode.Conflict, ErrorMessages.SupportRequestAlreadyResolved);
    }

    // Une réponse vide est refusée sur son champ ; un état inconnu est refusé ; une demande inconnue n'existe pas.
    [Fact]
    public async Task WrongContentStatusOrRequestIsRefused()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var request = AddRequest(api, null);

        var emptyAnswer = await SendAsync(administrator, HttpMethod.Post, "/api/admin/support-requests/" + request.Id + "/responses", new { content = "  " });
        var unknownStatus = await SendAsync(administrator, HttpMethod.Get, "/api/admin/support-requests?status=Sent");
        var unknownRequest = await SendAsync(administrator, HttpMethod.Get, "/api/admin/support-requests/" + Guid.NewGuid());
        var unknownAnswer = await SendAsync(administrator, HttpMethod.Post, "/api/admin/support-requests/" + Guid.NewGuid() + "/responses", new { content = "Réponse" });

        Assert.Equal(HttpStatusCode.BadRequest, emptyAnswer.StatusCode);
        Assert.Equal(ErrorMessages.SupportAnswerBreaksRules, (await ReadJsonAsync(emptyAnswer)).GetProperty("errors").GetProperty("content")[0].GetString());
        Assert.Equal(ErrorMessages.SupportRequestStatusUnknown, (await ReadJsonAsync(unknownStatus)).GetProperty("errors").GetProperty("status")[0].GetString());
        Assert.Equal(HttpStatusCode.NotFound, unknownRequest.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownAnswer.StatusCode);
        Assert.Empty(api.SupportRepository.SavedResponses);
    }

    // --- Statistiques

    // Les comptes par état, avec les inscriptions Keycloak non confirmées, les connexions actives et les demandes par état : aucun
    // autre chiffre, aucun montant.
    [Fact]
    public async Task StatisticsGiveOnlyCountsWithoutMoney()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        api.Keycloak.Add(Guid.NewGuid(), OtherEmail, isEmailConfirmed: false);
        AddRequest(api, null);

        var response = await SendAsync(administrator, HttpMethod.Get, "/api/admin/statistics");

        Assert.True(response.Headers.CacheControl?.NoStore);
        var statistics = await ReadJsonAsync(response);
        Assert.Equal(new List<string> { "accounts", "recentLockouts", "activeBankConnections", "supportRequests" }, statistics.EnumerateObject().Select(property => property.Name).ToList());
        Assert.Equal(0, statistics.GetProperty("recentLockouts").GetInt32());
        var accounts = statistics.GetProperty("accounts");
        Assert.Equal(["notConfirmed", "active", "beingDeleted"], accounts.EnumerateObject().Select(property => property.Name));
        Assert.Equal((1, 1, 0),
            (accounts.GetProperty("notConfirmed").GetInt32(), accounts.GetProperty("active").GetInt32(), accounts.GetProperty("beingDeleted").GetInt32()));
        Assert.Equal(1, statistics.GetProperty("supportRequests").GetProperty("sent").GetInt32());
    }

    // Un compte Keycloak qui ne s'est jamais connecté à l'application est trouvé comme une inscription, que l'administrateur
    // efface (204). Ensuite, il est inconnu (404) ; un compte qui a un profil ne s'efface pas d'ici (409).
    [Fact]
    public async Task AdministratorFindsThenDeletesASignupWithoutProfile()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var subject = Guid.NewGuid();
        api.Keycloak.Add(subject, OtherEmail, createdAt: new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc));
        var withProfile = LogInWithToken(api, "relie@exemple.test");

        var found = await SendAsync(administrator, HttpMethod.Post, SearchEndpoint, new { email = OtherEmail });
        var response = await ReadJsonAsync(found);
        Assert.Equal(JsonValueKind.Null, response.GetProperty("account").ValueKind);
        var signup = response.GetProperty("signup");
        Assert.Equal(
            (subject, OtherEmail, true, new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc)),
            (signup.GetProperty("keycloakId").GetGuid(), signup.GetProperty("email").GetString(), signup.GetProperty("isEmailConfirmed").GetBoolean(),
                signup.GetProperty("signedUpAt").GetDateTime().ToUniversalTime()));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(administrator, HttpMethod.Delete, "/api/admin/signups/" + subject)).StatusCode);
        Assert.Null(api.Keycloak.Get(subject));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(administrator, HttpMethod.Delete, "/api/admin/signups/" + subject)).StatusCode);
        var refused = await SendAsync(administrator, HttpMethod.Delete, "/api/admin/signups/" + withProfile.Subject);
        await AssertProblemTitleAsync(refused, HttpStatusCode.Conflict, ErrorMessages.SignupHasProfile);
        Assert.NotNull(api.Keycloak.Get(withProfile.Subject));
    }

    // Un compte ou une demande inconnus répondent 404, au lien de désactivation comme à la clôture.
    [Fact]
    public async Task UnknownAccountOrRequestIsNotFound()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);

        var link = await SendAsync(administrator, HttpMethod.Post, "/api/admin/accounts/" + Guid.NewGuid() + "/two-factor-link");
        var resolution = await SendAsync(administrator, HttpMethod.Post, "/api/admin/support-requests/" + Guid.NewGuid() + "/resolve");

        Assert.Equal(HttpStatusCode.NotFound, link.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, resolution.StatusCode);
    }

    // Une réponse que d'autres requêtes empêchent à chaque essai répond 409 : rien n'est enregistré, l'administrateur peut réessayer.
    [Fact]
    public async Task AnswerThatNeverSavesAsksToRetry()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        var request = AddRequest(api, null);
        api.AdministrationRepository.Conflicts = DatabaseChangesSavingService.MaximumTries;

        var response = await SendAsync(administrator, HttpMethod.Post, "/api/admin/support-requests/" + request.Id + "/responses", new { content = "Réponse" });

        await AssertProblemTitleAsync(response, HttpStatusCode.Conflict, ErrorMessages.SupportRequestChangedMeanwhile);
        Assert.Empty(api.SupportRepository.SavedResponses);
    }

    // Keycloak injoignable : chaque route d'administration répond 503, au format des erreurs, car la double authentification
    // de l'administrateur se relit chez Keycloak avant chaque route. Rien n'est noté comme un accès refusé.
    [Fact]
    public async Task KeycloakOutageAnswersServiceUnavailable()
    {
        using var api = new ApiFactoryWithFakes();
        var administrator = LogInAdministrator(api);
        api.Keycloak.IsDown = true;

        var search = await SendAsync(administrator, HttpMethod.Post, SearchEndpoint, new { email = OtherEmail });
        await AssertProblemTitleAsync(search, HttpStatusCode.ServiceUnavailable, ErrorMessages.IdentityServiceUnavailable);
        var statistics = await SendAsync(administrator, HttpMethod.Get, "/api/admin/statistics");
        await AssertProblemTitleAsync(statistics, HttpStatusCode.ServiceUnavailable, ErrorMessages.IdentityServiceUnavailable);
        Assert.Equal(0, CountAccessDenied(api, administrator.Account));
    }
}
