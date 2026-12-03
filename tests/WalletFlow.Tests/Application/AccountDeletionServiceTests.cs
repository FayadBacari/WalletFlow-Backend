using WalletFlow.Application.AccountDeletion;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using static WalletFlow.Tests.Application.AccountServicesWithFakeTools;

namespace WalletFlow.Tests.Application;

// Vérifie la suppression d'un compte avec de faux outils (GR Suppression, SS §2, §7 et §11) : la demande, confirmée par une
// connexion récente à Keycloak, avec tout ce qu'elle ferme, la révocation des banques, et l'effacement 30 jours après.
public class AccountDeletionServiceTests
{
    private readonly AccountServicesWithFakeTools tools = new AccountServicesWithFakeTools();

    private DateTime Now => tools.Now;

    // Demande la suppression, avec une connexion à Keycloak de ce moment (il y a 10 secondes par défaut).
    private async Task<AccountDeletionResult> RequestAsync(Guid userId, DateTime? loggedInAt = null)
    {
        return await AccountSettingsServices.CreateAccountDeletion(tools).RequestAsync(new AccountDeletionAttempt
        {
            UserId = userId,
            KeycloakLoginAt = loggedInAt ?? Now.AddSeconds(-10),
            IpAddress = IpAddress
        });
    }

    // Ajoute une connexion bancaire active à ce compte.
    private BankConnection AddConnection(Guid userId, string externalId)
    {
        var connection = new BankConnection
        {
            ExternalConnectionId = externalId,
            BankName = "Banque",
            AuthorizationExpiresAt = Now.AddDays(90),
            UserId = userId
        };
        tools.BankRepository.SavedConnections.Add(connection);

        return connection;
    }

    // Les événements du journal de ce type.
    private List<SecurityEvent> Events(SecurityEventType type)
    {
        return tools.SecurityEventRepository.SavedSecurityEvents.Where(securityEvent => securityEvent.Type == type).ToList();
    }

    // Une connexion récente demande la suppression : effacement dans 30 jours, les liens du compte effacés, et seulement les siens,
    // l'e-mail de confirmation, les sessions Keycloak du compte fermées, et la banque du compte révoquée puis marquée expirée.
    [Fact]
    public async Task RecentLoginRequestsTheDeletionClosesEverythingAndRevokesTheBank()
    {
        var account = tools.AddAccount();
        var other = tools.AddAccount("autre@exemple.test");
        tools.AccountRepository.SavedEmailTokens.Add(new EmailToken { Type = EmailTokenType.TwoFactorDeactivation, TokenHash = "lien-1", ExpiresAt = Now.AddHours(24), UserId = account.Id });
        tools.AccountRepository.SavedEmailTokens.Add(new EmailToken { Type = EmailTokenType.TwoFactorDeactivation, TokenHash = "lien-autre", ExpiresAt = Now.AddHours(24), UserId = other.Id });
        var connection = AddConnection(account.Id, "session-banque");
        var otherConnection = AddConnection(other.Id, "session-banque-autre");

        var result = await RequestAsync(account.Id);

        var requested = Assert.IsType<AccountDeletionResult.Requested>(result);
        Assert.Equal((Now.AddDays(30), false), (requested.ErasesAt, requested.AreKeycloakSessionsLeftOpen));
        Assert.Equal(Now, account.DeletionRequestedAt);
        Assert.Equal("lien-autre", Assert.Single(tools.AccountRepository.SavedEmailTokens).TokenHash);
        var email = Assert.Single(tools.EmailRequests.SavedRequests);
        Assert.Equal((EmailRequestType.DeletionRequest, (Guid?)account.Id), (email.Type, email.UserId));
        Assert.Equal([account.KeycloakSubject], tools.Keycloak.LoggedOut.ToList());
        Assert.Equal(new List<string> { "session-banque" }, tools.BankProvider.RevokedSessions);
        Assert.Equal((BankConnectionStatus.Expired, BankConnectionStatus.Active), (connection.Status, otherConnection.Status));
        Assert.Single(Events(SecurityEventType.DeletionRequest), securityEvent =>
            securityEvent.Result == SecurityEventResult.Success && securityEvent.UserId == account.Id && Equals(securityEvent.IpAddress, IpAddress));
    }

    // Une connexion de plus de 5 minutes ne demande rien : l'utilisateur doit se reconnecter. Rien n'est noté ni envoyé.
    [Fact]
    public async Task OldLoginChangesNothing()
    {
        var account = tools.AddAccount();

        var result = await RequestAsync(account.Id, Now - RecentLoginRules.MaximumAge - TimeSpan.FromSeconds(1));

        Assert.IsType<AccountDeletionResult.ReauthenticationRequired>(result);
        Assert.Null(account.DeletionRequestedAt);
        Assert.Empty(tools.EmailRequests.SavedRequests);
        Assert.Empty(tools.SecurityEventRepository.SavedSecurityEvents);
        Assert.Empty(tools.Keycloak.LoggedOut);
    }

    // Keycloak en panne à la fermeture des sessions : la demande passe quand même, et le dit.
    [Fact]
    public async Task KeycloakDownStillRequestsTheDeletion()
    {
        var account = tools.AddAccount();
        tools.Keycloak.IsDown = true;

        var result = await RequestAsync(account.Id);

        Assert.True(Assert.IsType<AccountDeletionResult.Requested>(result).AreKeycloakSessionsLeftOpen);
        Assert.Equal(Now, account.DeletionRequestedAt);
    }

    // Un compte effacé entre-temps donne AccountGone.
    [Fact]
    public async Task ErasedAccountGetsAccountGone()
    {
        Assert.IsType<AccountDeletionResult.AccountGone>(await RequestAsync(Guid.NewGuid()));
    }

    // SS §7 : si le prestataire ne répond pas, la demande est acceptée quand même ; la connexion reste à révoquer, et la tâche de
    // fond la révoque à son passage suivant.
    [Fact]
    public async Task ProviderDownLeavesTheRevocationToTheBackgroundTask()
    {
        var account = tools.AddAccount();
        var connection = AddConnection(account.Id, "session-banque");
        tools.BankProvider.RevocationFails = true;

        var result = await RequestAsync(account.Id);
        var revocation = AccountSettingsServices.CreateBankRevocation(tools);
        var toRevokeWhileDown = await revocation.FindConnectionsToRevokeAsync();
        tools.BankProvider.RevocationFails = false;
        var revokedLater = await revocation.TryRevokeAsync(connection.Id, null);

        Assert.IsType<AccountDeletionResult.Requested>(result);
        Assert.Equal(new List<Guid> { connection.Id }, toRevokeWhileDown);
        Assert.True(revokedLater);
        Assert.Equal(BankConnectionStatus.Expired, connection.Status);
        Assert.Empty(await revocation.FindConnectionsToRevokeAsync());
    }

    // Une session renouvelée chez le prestataire juste avant que la connexion soit marquée expirée n'est pas révoquée : la
    // connexion n'est pas marquée, et reste à révoquer.
    [Fact]
    public async Task ConnectionRenewedMeanwhileStaysToRevoke()
    {
        var account = tools.AddAccount();
        account.RequestDeletion(Now);
        var connection = AddConnection(account.Id, "session-banque");
        tools.BankRepository.OtherRequestBeforeCheckedSave = renewed => renewed.Renew("nouvelle-session", Now.AddDays(180));
        var revocation = AccountSettingsServices.CreateBankRevocation(tools);

        var revoked = await revocation.TryRevokeAsync(connection.Id, null);

        Assert.False(revoked);
        Assert.Equal(("nouvelle-session", BankConnectionStatus.Active), (connection.ExternalConnectionId, connection.Status));
        Assert.Equal(new List<Guid> { connection.Id }, await revocation.FindConnectionsToRevokeAsync());
    }

    // Une connexion qui annule la suppression pendant le passage de la tâche de fond arrête la révocation qui restait à faire :
    // l'utilisateur garde sa banque, sans autorisation à renouveler.
    [Fact]
    public async Task CancelledDeletionKeepsTheBankStillToRevoke()
    {
        var account = tools.AddAccount();
        account.RequestDeletion(Now);
        var connection = AddConnection(account.Id, "session-banque");
        var revocation = AccountSettingsServices.CreateBankRevocation(tools);
        var toRevoke = await revocation.FindConnectionsToRevokeAsync();
        account.CancelDeletion();

        var revoked = await revocation.TryRevokeAsync(connection.Id, null);

        Assert.Equal(new List<Guid> { connection.Id }, toRevoke);
        Assert.False(revoked);
        Assert.Empty(tools.BankProvider.RevokedSessions);
        Assert.Equal(BankConnectionStatus.Active, connection.Status);
    }

    // Une deuxième demande, d'un autre appareil au même instant, ne repousse pas l'effacement et n'envoie rien de plus.
    [Fact]
    public async Task SecondRequestKeepsTheFirstErasureDate()
    {
        var account = tools.AddAccount();
        account.RequestDeletion(Now.AddDays(-5));

        var result = await RequestAsync(account.Id);

        Assert.Equal(Now.AddDays(25), Assert.IsType<AccountDeletionResult.Requested>(result).ErasesAt);
        Assert.Equal(Now.AddDays(-5), account.DeletionRequestedAt);
        Assert.Empty(tools.EmailRequests.SavedRequests);
        Assert.Empty(Events(SecurityEventType.DeletionRequest));
    }

    // Le compte est effacé une minute après ses 30 jours, pas avant, chez Keycloak d'abord, avec l'e-mail qui le confirme : il ne
    // vise plus de compte, et garde l'adresse.
    [Fact]
    public async Task AccountIsErasedAMinuteAfterItsThirtyDaysWithItsEmail()
    {
        var account = tools.AddAccount();
        account.RequestDeletion(Now);
        var erasure = AccountSettingsServices.CreateAccountErasure(tools);

        tools.Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromTicks(1));
        var dueTooEarly = await erasure.FindAccountsToEraseAsync();
        tools.Clock.Advance(TimeSpan.FromTicks(1));
        var due = await erasure.FindAccountsToEraseAsync();
        var erasedWithinTheMargin = await erasure.EraseAsync(account.Id);
        tools.Clock.Advance(AccountErasureService.KeycloakMargin);
        var erased = await erasure.EraseAsync(account.Id);

        Assert.Empty(dueTooEarly);
        Assert.Equal(new List<Guid> { account.Id }, due);
        Assert.False(erasedWithinTheMargin);
        Assert.True(erased);
        Assert.Equal([account.KeycloakSubject], tools.Keycloak.Deleted.ToList());
        Assert.DoesNotContain(account, tools.AccountRepository.SavedUsers);
        var email = Assert.Single(tools.EmailRequests.SavedRequests);
        Assert.Equal((EmailRequestType.AccountErasure, (Guid?)null, (string?)AccountEmail), (email.Type, email.UserId, email.EmailAddress));
    }

    // Une connexion qui annule la demande au même instant que l'effacement le fait échouer : le passage suivant relit le compte,
    // qui n'est plus à effacer. Rien ne part.
    [Fact]
    public async Task LoginAtTheSameInstantKeepsTheAccount()
    {
        var account = tools.AddAccount();
        account.RequestDeletion(Now.AddDays(-31));
        tools.AccountRepository.DeletionCancelledBeforeCheckedSave = true;

        var erased = await AccountSettingsServices.CreateAccountErasure(tools).EraseAsync(account.Id);

        Assert.False(erased);
        Assert.Contains(account, tools.AccountRepository.SavedUsers);
        Assert.Null(account.DeletionRequestedAt);
        Assert.Empty(tools.EmailRequests.SavedRequests);
    }

    // Un compte sans demande de suppression, ou inconnu, n'est jamais effacé.
    [Fact]
    public async Task AccountWithoutRequestIsNeverErased()
    {
        var account = tools.AddAccount();
        var erasure = AccountSettingsServices.CreateAccountErasure(tools);

        Assert.False(await erasure.EraseAsync(account.Id));
        Assert.False(await erasure.EraseAsync(Guid.NewGuid()));
        Assert.Contains(account, tools.AccountRepository.SavedUsers);
    }
}
