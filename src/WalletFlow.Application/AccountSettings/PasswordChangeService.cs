using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Application.UserSessions;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.AccountSettings;

// Cas d'utilisation : l'utilisateur connecté change son mot de passe (GR Compte, SS §2 et §3).
// Le nouveau mot de passe, la fermeture de toutes les sessions et la nouvelle session en cours partent ensemble, en une transaction :
// aucune session ne peut survivre au changement, même si le serveur s'arrête au mauvais moment.
public class PasswordChangeService
{
    private readonly IUserSessionRepository sessionRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly DatabaseChangesSavingService savingService;
    private readonly SecurityJournalService securityJournal;
    private readonly AccountIdentityCheckingService identityChecking;
    private readonly NewPasswordPolicy newPasswordPolicy;
    private readonly ISecureTokenGenerator tokenGenerator;
    private readonly TimeProvider clock;

    // Reçoit les outils dont le changement de mot de passe a besoin.
    public PasswordChangeService(
        IUserSessionRepository sessionRepository,
        IEmailRequestRepository emailRequests,
        DatabaseChangesSavingService savingService,
        SecurityJournalService securityJournal,
        AccountIdentityCheckingService identityChecking,
        NewPasswordPolicy newPasswordPolicy,
        ISecureTokenGenerator tokenGenerator,
        TimeProvider clock)
    {
        this.sessionRepository = sessionRepository;
        this.emailRequests = emailRequests;
        this.savingService = savingService;
        this.securityJournal = securityJournal;
        this.identityChecking = identityChecking;
        this.newPasswordPolicy = newPasswordPolicy;
        this.tokenGenerator = tokenGenerator;
        this.clock = clock;
    }

    // Change le mot de passe. Les règles du nouveau mot de passe passent d'abord : ce contrôle ne dit rien du compte,
    // et un mot de passe refusé ne demande aucun hachage. Le même mot de passe que l'actuel est accepté.
    public async Task<PasswordChangeResult> ChangeAsync(PasswordChangeAttempt attempt, CancellationToken cancellationToken = default)
    {
        var normalizedNewPassword = PasswordRules.Normalize(attempt.NewPassword);
        var refusal = await newPasswordPolicy.FindRefusalAsync(normalizedNewPassword, cancellationToken);

        if (refusal == NewPasswordRefusal.BreaksRules)
        {
            return new PasswordChangeResult.NewPasswordBreaksRules();
        }

        if (refusal == NewPasswordRefusal.Breached)
        {
            return new PasswordChangeResult.NewPasswordBreached();
        }

        var account = await identityChecking.FindAccountAsync(attempt.UserId, cancellationToken);
        if (account == null)
        {
            return new PasswordChangeResult.WrongPassword();
        }

        var check = await identityChecking.CheckAsync(account, attempt.CurrentPassword, attempt.Code, SecurityEventType.PasswordChange, attempt.IpAddress, cancellationToken);
        if (check.IsLimitReached)
        {
            return new PasswordChangeResult.TooManyPasswordChecks();
        }

        if (check.Identity is not CheckedIdentity identity)
        {
            return AnswerRefusal(check.IsTwoFactorEnabled);
        }

        var newSessionToken = tokenGenerator.GenerateToken();
        var newPasswordHash = await newPasswordPolicy.HashAsync(normalizedNewPassword, cancellationToken);

        var saved = await savingService.SaveWithRetriesAsync(
            () => PrepareNewPasswordAsync(identity, newPasswordHash, newSessionToken.Hash, cancellationToken),
            false,
            cancellationToken);
        if (!saved)
        {
            await identityChecking.RecordRefusalAsync(identity, SecurityEventType.PasswordChange);
            return AnswerRefusal(identity.IsTwoFactorEnabled);
        }

        return new PasswordChangeResult.Changed { SessionToken = newSessionToken.Token };
    }

    // Un passage : relit le compte, vérifie que ce qui vient d'être contrôlé est toujours valable, puis prépare en une fois
    // le nouveau mot de passe, le code utilisé s'il y en a un, la fermeture de toutes les sessions,
    // la nouvelle session en cours, l'événement du journal et l'alerte du changement (GR Notif).
    // Donne faux si une récupération ou un autre changement est passé.
    private async Task<PreparedChanges<bool>> PrepareNewPasswordAsync(
        CheckedIdentity identity,
        string newPasswordHash,
        string newSessionTokenHash,
        CancellationToken cancellationToken = default)
    {
        var account = await identityChecking.FindUnchangedAccountAsync(identity, cancellationToken);
        if (account == null || !await identityChecking.TryPrepareCodeUseAsync(account, identity, cancellationToken))
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        var now = clock.GetUtcNow().UtcDateTime;

        account.ReplacePasswordHash(newPasswordHash);
        await sessionRepository.PrepareAllSessionsRemovalAsync(identity.UserId, cancellationToken);
        // La nouvelle session repart pour 12 heures : le mot de passe vient d'être redemandé.
        sessionRepository.PrepareSession(new UserSession(newSessionTokenHash, identity.UserId, now));
        securityJournal.PrepareEvent(SecurityEventType.PasswordChange, SecurityEventResult.Success, identity.UserId, identity.IpAddress);
        emailRequests.PrepareRequest(EmailRequest.ForPasswordChange(identity.UserId, now));

        return PreparedChanges<bool>.SaveThenReturn(true);
    }

    // Avec la double authentification, un mauvais mot de passe et un mauvais code reçoivent le même refus : une session volée ne
    // peut pas servir à tester des mots de passe un par un.
    private static PasswordChangeResult AnswerRefusal(bool isTwoFactorEnabled)
    {
        return isTwoFactorEnabled ? new PasswordChangeResult.WrongPasswordOrCode() : new PasswordChangeResult.WrongPassword();
    }
}
