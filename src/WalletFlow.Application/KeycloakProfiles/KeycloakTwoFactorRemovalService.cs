using System.Net;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation : l'utilisateur d'un compte Keycloak désactive sa double authentification (GR Auth). Seul, Keycloak retire
// l'application mais garde les 12 codes de secours, et n'en donne pas de nouveaux à la réactivation tant qu'ils restent : l'API
// retire les deux par son compte de service. Comme pour l'export, l'identité se confirme par une connexion à Keycloak de moins de
// 5 minutes. L'alerte « double authentification désactivée » part par la file d'e-mails, et le journal note la désactivation.
public class KeycloakTwoFactorRemovalService
{
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly IUserAccountRepository accountRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly IEmailRequestRepository emailRequests;
    private readonly SecurityJournalService securityJournal;
    private readonly TimeProvider clock;

    // Reçoit les comptes de Keycloak, l'accès aux comptes, l'enregistrement, la file d'e-mails, le journal de sécurité et
    // l'horloge.
    public KeycloakTwoFactorRemovalService(
        IKeycloakAccounts keycloakAccounts,
        IUserAccountRepository accountRepository,
        DatabaseChangesSavingService savingService,
        IEmailRequestRepository emailRequests,
        SecurityJournalService securityJournal,
        TimeProvider clock)
    {
        this.keycloakAccounts = keycloakAccounts;
        this.accountRepository = accountRepository;
        this.savingService = savingService;
        this.emailRequests = emailRequests;
        this.securityJournal = securityJournal;
        this.clock = clock;
    }

    // Retire l'application d'authentification et les codes de secours du compte, si sa connexion à Keycloak est récente. Une
    // double authentification déjà désactivée donne TwoFactorNotEnabled, mais des codes de secours restés seuls sont retirés quand
    // même : la prochaine activation en donnera 12 nouveaux. Une panne de Keycloak lève KeycloakUnavailableException.
    public async Task<KeycloakTwoFactorRemovalResult> RemoveAsync(
        Guid userId,
        DateTime keycloakLoginAt,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);
        if (account == null)
        {
            return new KeycloakTwoFactorRemovalResult.AccountGone();
        }

        if (!RecentLoginRules.IsRecent(keycloakLoginAt, clock.GetUtcNow().UtcDateTime))
        {
            return new KeycloakTwoFactorRemovalResult.ReauthenticationRequired();
        }

        return await savingService.SaveWithRetriesAsync(
            () => PrepareRemovalAsync(userId, account.KeycloakSubject, ipAddress, cancellationToken),
            new KeycloakTwoFactorRemovalResult.NotSaved(),
            cancellationToken);
    }

    // Un passage : relit le compte et son état chez Keycloak, retire la double authentification, puis prépare l'alerte et
    // l'événement du journal, avec le contrôle du compte. Deux demandes simultanées passent ainsi l'une après l'autre : la seconde
    // recommence, relit chez Keycloak une double authentification déjà retirée, et ne prévient pas une deuxième fois.
    private async Task<PreparedChanges<KeycloakTwoFactorRemovalResult>> PrepareRemovalAsync(
        Guid userId,
        Guid keycloakSubject,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);
        var state = account?.KeycloakSubject == keycloakSubject ? await keycloakAccounts.FindAsync(keycloakSubject, cancellationToken) : null;
        if (account == null || state == null)
        {
            return PreparedChanges<KeycloakTwoFactorRemovalResult>.NothingToSave(new KeycloakTwoFactorRemovalResult.AccountGone());
        }

        await keycloakAccounts.RemoveTwoFactorAsync(keycloakSubject, cancellationToken);
        if (!state.IsTwoFactorEnabled)
        {
            return PreparedChanges<KeycloakTwoFactorRemovalResult>.NothingToSave(new KeycloakTwoFactorRemovalResult.TwoFactorNotEnabled());
        }

        accountRepository.PrepareUnchangedCheck(account);
        emailRequests.PrepareRequest(EmailRequest.ForTwoFactorDeactivation(userId, clock.GetUtcNow().UtcDateTime));
        securityJournal.PrepareEvent(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Success, userId, ipAddress);

        return PreparedChanges<KeycloakTwoFactorRemovalResult>.SaveThenReturn(new KeycloakTwoFactorRemovalResult.Removed());
    }
}
