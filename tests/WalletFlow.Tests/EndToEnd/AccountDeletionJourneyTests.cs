using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Application.Emails;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Emails;
using WalletFlow.Tests.Api;
using WalletFlow.Tests.Fakes;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.EndToEnd.KeycloakJourneySteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Parcourt la suppression du compte comme un utilisateur de l'application, avec ses jetons de Keycloak, sur la vraie API et la
// vraie base de test (GR Suppression, SS §6, §7 et §9) : seuls Keycloak, le prestataire et l'envoi des e-mails sont faux. Les
// cascades, le déclencheur du journal, les versions de ligne et la file d'e-mails sont les vrais.
[Collection(RealDatabaseCollection.Name)]
public class AccountDeletionJourneyTests
{
    private const string DeletionEndpoint = "/api/account/delete";
    private const string ConnectionsEndpoint = "/api/bank-connections";
    private const string VisitorAddress = "198.51.100.23";

    // Lit le corps JSON d'une réponse réussie.
    private static async Task<JsonElement> ReadSuccessAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    // Connecte la banque des tests comme la page de retour du site, et renvoie l'identifiant de la connexion.
    private static async Task<Guid> ConnectBankAsync(ApiFactoryWithRealDatabase api, HttpClient client)
    {
        await ReadSuccessAsync(await client.PostAsJsonAsync(ConnectionsEndpoint, new { bankName = FakeBankDataProvider.BankName }));
        var state = api.BankProvider.AuthorizationRequests.Last().State;
        api.BankProvider.AddSession("code-suppression", new TestBankAccount("stable-suppression", "Compte courant", "EUR", 10_000));

        var connected = await ReadSuccessAsync(await client.PostAsJsonAsync(ConnectionsEndpoint + "/finish", new { code = "code-suppression", state = state }));

        return connected.GetProperty("connectionId").GetGuid();
    }

    // Donne un client qui envoie un jeton de ce compte, né d'une connexion à Keycloak il y a 5 secondes, avec son installation et
    // l'adresse IP du visiteur.
    private static HttpClient CreateClientLoggedInNow(ApiFactoryWithKeycloakTokens api, Guid subject, string email)
    {
        var token = KeycloakTestTokens.Create(subject, email, claims => claims["auth_time"] = KeycloakTestTokens.ToSeconds(DateTimeOffset.UtcNow.AddSeconds(-5)));
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = KeycloakTestTokens.AsHeader(token);
        client.DefaultRequestHeaders.Add(WalletFlowAuthentication.InstallationHeader, InstallationOf(subject).ToString());
        client.DefaultRequestHeaders.Add(VisitorAddressStartupFilter.VisitorAddressHeader, VisitorAddress);

        return client;
    }

    // Attend que la tâche de fond ait envoyé l'e-mail de cet objet à cette adresse, puis le donne.
    private static async Task<EmailMessage> WaitForEmailAsync(ApiFactoryWithRealDatabase api, string email, string subject)
    {
        await ApiTestValues.WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(email, subject).Count == 1);

        return api.EmailSender.FindSentEmailsTo(email, subject)[0];
    }

    // L'utilisateur demande la suppression, l'annule en se reconnectant, la redemande, puis le compte est effacé 30 jours après.
    [Fact]
    public async Task UserRequestsCancelsThenGetsTheAccountErasedThroughTheRealApi()
    {
        using var api = new ApiFactoryWithKeycloakTokens();
        var email = CreateUniqueEmail("parcours-suppression");

        try
        {
            var firstLogin = await CreateKeycloakUserAsync(api, email);
            firstLogin.DefaultRequestHeaders.Add(VisitorAddressStartupFilter.VisitorAddressHeader, VisitorAddress);
            var connectionId = await ConnectBankAsync(api, firstLogin);
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var profile = await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Email == email);
            var (userId, subject) = (profile.Id, profile.KeycloakSubject);
            var visitorIp = IPAddress.Parse(VisitorAddress);

            // La demande : les sessions Keycloak sont fermées, les jetons d'avant ne servent plus, la banque est révoquée, et un
            // e-mail donne le jour de l'effacement.
            var requested = await ReadSuccessAsync(await firstLogin.PostAsync(DeletionEndpoint, null));
            var requestedAt = (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Id == userId)).DeletionRequestedAt!.Value;
            var erasureDay = DateOnly.FromDateTime(UsersCalendar.ConvertToUsersTime(AccountDeletionRules.FindErasureMoment(requestedAt)));
            Assert.Equal(erasureDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), requested.GetProperty("erasureDate").GetString());
            var afterRequest = await firstLogin.GetAsync("/api/categories");
            Assert.Equal(HttpStatusCode.Unauthorized, afterRequest.StatusCode);
            Assert.Equal(["reauthenticationRequired"], await ReadErrorKeysAsync(afterRequest));
            Assert.Equal([subject], api.Keycloak.LoggedOut);
            var connection = await databaseContext.BankConnections.AsNoTracking().SingleAsync(row => row.Id == connectionId);
            Assert.Equal(BankConnectionStatus.Expired, connection.Status);
            Assert.Equal(new List<string> { connection.ExternalConnectionId }, api.BankProvider.RevokedSessions);
            Assert.Equal(1, await databaseContext.SecurityEvents.CountAsync(row =>
                row.UserId == userId && row.Type == SecurityEventType.DeletionRequest && row.Result == SecurityEventResult.Success
                && row.IpAddress == visitorIp));
            Assert.Equal(1, await databaseContext.SecurityEvents.CountAsync(row =>
                row.UserId == userId && row.Type == SecurityEventType.BankDisconnection && row.Result == SecurityEventResult.Success));
            var requestEmail = await WaitForEmailAsync(api, email, "La suppression de ton compte WalletFlow est demandée");
            Assert.Contains("effacés définitivement le " + FrenchDates.WriteDay(erasureDay) + ".", requestEmail.Body);

            // Une nouvelle connexion à Keycloak annule la demande, et le dit. La banque reste à renouveler. La demande est reculée
            // de 30 secondes : la date de connexion d'un jeton est à la seconde.
            await SetDeletionRequestedAtAsync(subject, requestedAt.AddSeconds(-30));
            var secondLogin = CreateClientLoggedInNow(api, subject, email);
            Assert.Equal(HttpStatusCode.OK, (await secondLogin.GetAsync(ProfileEndpoint)).StatusCode);
            Assert.Null((await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Id == userId)).DeletionRequestedAt);
            Assert.Equal(1, await databaseContext.SecurityEvents.CountAsync(row =>
                row.UserId == userId && row.Type == SecurityEventType.DeletionCancellation && row.Result == SecurityEventResult.Success
                && row.IpAddress == visitorIp));
            Assert.Equal(BankConnectionStatus.Expired, (await databaseContext.BankConnections.AsNoTracking().SingleAsync(row => row.Id == connectionId)).Status);
            await WaitForEmailAsync(api, email, "La suppression de ton compte WalletFlow est annulée");

            // Une nouvelle demande, puis 30 jours passent : le passage de la tâche horaire efface le compte, chez Keycloak d'abord,
            // sans révoquer deux fois.
            await ReadSuccessAsync(await secondLogin.PostAsync(DeletionEndpoint, null));
            var eventIds = await databaseContext.SecurityEvents.Where(row => row.UserId == userId).Select(row => row.Id).ToListAsync();
            var secondRequestAt = (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Id == userId)).DeletionRequestedAt!.Value;
            await databaseContext.Users
                .Where(row => row.Id == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletionRequestedAt, secondRequestAt - AccountDeletionRules.ErasureDelay - TimeSpan.FromHours(1)));

            await new AccountDeletionBackgroundService(
                api.Services.GetRequiredService<IServiceScopeFactory>(),
                new FakeBackgroundTaskLocks(),
                api.Services.GetRequiredService<TimeProvider>(),
                new BackgroundTaskHealth(),
                NullLogger<AccountDeletionBackgroundService>.Instance).RunPassAsync();

            Assert.Equal([subject], api.Keycloak.Deleted);
            Assert.False(await databaseContext.Users.AnyAsync(row => row.Id == userId));
            Assert.False(await databaseContext.BankConnections.AnyAsync(row => row.Id == connectionId));
            Assert.Single(api.BankProvider.RevokedSessions);
            var keptEvents = await databaseContext.SecurityEvents.AsNoTracking().Where(row => eventIds.Contains(row.Id)).ToListAsync();
            Assert.Equal(eventIds.Count, keptEvents.Count);
            Assert.Contains(keptEvents, row => row.Type == SecurityEventType.DeletionRequest);
            Assert.All(keptEvents, row => Assert.Equal(((Guid?)null, (IPAddress?)null), (row.UserId, row.IpAddress)));
            var erasureEmail = await WaitForEmailAsync(api, email, "Ton compte WalletFlow est effacé");
            Assert.DoesNotContain("http", erasureEmail.Body);
            await ApiTestValues.WaitUntilAsync(() => !databaseContext.EmailRequests.Any(row => row.EmailAddress == email));
        }
        finally
        {
            await DeleteAccountAsync(email);
            await DeleteQueuedEmailsToAsync(email);
        }
    }
}
