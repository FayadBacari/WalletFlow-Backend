using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Application.UserSessions;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Cas d'utilisation : un visiteur qui a donné le bon mot de passe finit sa connexion avec un code (GR Auth, SS §2 et §6).
public class TwoFactorLoginService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly SecurityJournalService securityJournal;
    private readonly WaitingLogins waitingLogins;
    private readonly TwoFactorCodeCheckingService codeCheckingService;
    private readonly UserSessionOpeningService sessionOpeningService;

    // Reçoit les outils dont la fin de la connexion a besoin.
    public TwoFactorLoginService(
        IUserAccountRepository accountRepository,
        SecurityJournalService securityJournal,
        WaitingLogins waitingLogins,
        TwoFactorCodeCheckingService codeCheckingService,
        UserSessionOpeningService sessionOpeningService)
    {
        this.accountRepository = accountRepository;
        this.securityJournal = securityJournal;
        this.waitingLogins = waitingLogins;
        this.codeCheckingService = codeCheckingService;
        this.sessionOpeningService = sessionOpeningService;
    }

    // Vérifie le code de la connexion en attente, puis ouvre la session. Seul ce moment rend la connexion réussie (GR Auth).
    public async Task<TwoFactorLoginResult> FinishAsync(TwoFactorCodeAttempt attempt, CancellationToken cancellationToken = default)
    {
        if (attempt.WaitingLoginToken == null)
        {
            return new TwoFactorLoginResult.LoginMustRestart();
        }

        var waitingLoginToken = attempt.WaitingLoginToken;
        // L'essai est compté même si le client raccroche : il ne peut pas essayer plus de 5 codes en abandonnant ses requêtes.
        var waitingLogin = await waitingLogins.TryCountCodeAttemptAsync(waitingLoginToken);

        if (waitingLogin == null)
        {
            return new TwoFactorLoginResult.LoginMustRestart();
        }

        var account = await accountRepository.FindByIdAsync(waitingLogin.AccountId, cancellationToken);

        if (account == null || !IsStillValid(waitingLogin, account))
        {
            return await AbandonAsync(waitingLoginToken, account?.Id, attempt, cancellationToken);
        }

        // Lu avant la vérification, pas après : l'enregistrement contrôlera que ce secret, celui qui a servi au contrôle, est toujours le bon.
        var encryptedTotpSecret = account.EncryptedTotpSecret;
        var codeCheck = await codeCheckingService.CheckAsync(account, attempt.Code, cancellationToken);

        if (!codeCheck.IsCodeValid)
        {
            return await RefuseWrongCodeAsync(waitingLoginToken, waitingLogin, attempt, cancellationToken);
        }

        return await OpenSessionAsync(waitingLoginToken, waitingLogin, encryptedTotpSecret, codeCheck, attempt, cancellationToken);
    }

    // Une récupération du mot de passe ou une désactivation a pu passer pendant l'attente.
    private static bool IsStillValid(WaitingLogin waitingLogin, User account)
    {
        return account.IsTwoFactorEnabled
            && PasswordHashFingerprint.Matches(waitingLogin.PasswordFingerprint, account.PasswordHash);
    }

    // Note l'échec dans le journal. Au 5e mauvais code, la connexion doit recommencer, ce qui compte un essai de plus sur le compte (SS §6).
    private async Task<TwoFactorLoginResult> RefuseWrongCodeAsync(
        string waitingLoginToken,
        WaitingLogin waitingLogin,
        TwoFactorCodeAttempt attempt,
        CancellationToken cancellationToken = default)
    {
        if (waitingLogin.TriedCodeCount >= TwoFactorAuthenticationRules.MaximumCodesPerLogin)
        {
            return await AbandonAsync(waitingLoginToken, waitingLogin.AccountId, attempt, cancellationToken);
        }

        await securityJournal.SaveEventNowAsync(SecurityEventType.Login, SecurityEventResult.Failure, waitingLogin.AccountId, attempt.IpAddress);

        return new TwoFactorLoginResult.WrongCode();
    }

    // Ouvre la session, note le code comme utilisé, puis oublie la connexion en attente.
    private async Task<TwoFactorLoginResult> OpenSessionAsync(
        string waitingLoginToken,
        WaitingLogin waitingLogin,
        string? encryptedTotpSecret,
        TwoFactorCodeCheckResult codeCheck,
        TwoFactorCodeAttempt attempt,
        CancellationToken cancellationToken = default)
    {
        var session = await sessionOpeningService.TryOpenSessionAsync(new SuccessfulLogin
        {
            AccountId = waitingLogin.AccountId,
            PasswordFingerprint = waitingLogin.PasswordFingerprint,
            EncryptedTotpSecret = encryptedTotpSecret,
            BackupCodeId = codeCheck.BackupCodeId,
            AuthenticatorStep = codeCheck.AuthenticatorStep,
            IpAddress = attempt.IpAddress,
            DeviceToken = attempt.DeviceToken,
            SessionToken = attempt.SessionToken
        },
        cancellationToken);

        if (session == null)
        {
            return await AbandonAsync(waitingLoginToken, waitingLogin.AccountId, attempt, cancellationToken);
        }

        await waitingLogins.ForgetAsync(waitingLoginToken);

        return new TwoFactorLoginResult.LoggedIn
        {
            SessionToken = session.SessionToken,
            DeviceToken = session.DeviceToken,
            HasCancelledDeletion = session.HasCancelledDeletion
        };
    }

    // Oublie la connexion en attente, note l'échec dans le journal, et demande de recommencer.
    private async Task<TwoFactorLoginResult> AbandonAsync(string waitingLoginToken, Guid? accountId, TwoFactorCodeAttempt attempt, CancellationToken cancellationToken = default)
    {
        await waitingLogins.ForgetAsync(waitingLoginToken);

        await securityJournal.SaveEventNowAsync(SecurityEventType.Login, SecurityEventResult.Failure, accountId, attempt.IpAddress);

        return new TwoFactorLoginResult.LoginMustRestart();
    }
}
