using System.Net;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Cas d'utilisation : un utilisateur connecté active la double authentification, en deux temps (GR Auth, SS §2).
// Le mot de passe donne le secret, puis un premier code active tout : un code QR mal scanné n'enferme donc personne dehors.
public class TwoFactorActivationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly ITwoFactorAuthenticationRepository twoFactorRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly SecurityJournalService securityJournal;
    private readonly SessionPasswordCheck passwordCheck;
    private readonly ActivationSecrets activationSecrets;
    private readonly BackupCodeIssuing backupCodeIssuing;
    private readonly TwoFactorCodeCheckingService codeCheckingService;

    // Reçoit les outils dont l'activation a besoin.
    public TwoFactorActivationService(
        IUserAccountRepository accountRepository,
        ITwoFactorAuthenticationRepository twoFactorRepository,
        DatabaseChangesSavingService savingService,
        SecurityJournalService securityJournal,
        SessionPasswordCheck passwordCheck,
        ActivationSecrets activationSecrets,
        BackupCodeIssuing backupCodeIssuing,
        TwoFactorCodeCheckingService codeCheckingService)
    {
        this.accountRepository = accountRepository;
        this.twoFactorRepository = twoFactorRepository;
        this.savingService = savingService;
        this.securityJournal = securityJournal;
        this.passwordCheck = passwordCheck;
        this.activationSecrets = activationSecrets;
        this.backupCodeIssuing = backupCodeIssuing;
        this.codeCheckingService = codeCheckingService;
    }

    // Premier temps : le mot de passe redemandé donne le secret. Une session volée ne peut donc pas enfermer le propriétaire dehors (SS §2).
    // Rien n'est écrit dans le compte : le secret attend le premier code, chiffré, à part (voir ActivationSecrets).
    public async Task<TwoFactorActivationStartResult> StartAsync(Guid userId, string password, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null)
        {
            return new TwoFactorActivationStartResult.WrongPassword();
        }

        if (account.IsTwoFactorEnabled)
        {
            return new TwoFactorActivationStartResult.AlreadyEnabled();
        }

        var passwordOutcome = await passwordCheck.CheckAsync(account.Id, password, account.PasswordHash, cancellationToken);

        if (passwordOutcome == SessionPasswordCheckOutcome.TooManyChecks)
        {
            return new TwoFactorActivationStartResult.TooManyPasswordChecks();
        }

        if (passwordOutcome == SessionPasswordCheckOutcome.Wrong)
        {
            await securityJournal.SaveEventNowAsync(SecurityEventType.TwoFactorActivation, SecurityEventResult.Failure, userId, ipAddress);
            return new TwoFactorActivationStartResult.WrongPassword();
        }

        var started = await activationSecrets.StartAsync(userId, account.Email, cancellationToken);

        return new TwoFactorActivationStartResult.Started
        {
            Secret = started.Secret,
            SetupLink = started.SetupLink
        };
    }

    // Second temps : un premier code juste active tout, et les 10 codes de secours sont donnés une seule fois (GR Auth).
    public async Task<TwoFactorActivationFinishResult> FinishAsync(Guid userId, string code, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        var waitingSecret = await activationSecrets.FindWaitingAsync(userId, cancellationToken);

        if (waitingSecret == null)
        {
            return new TwoFactorActivationFinishResult.ActivationMustRestart();
        }

        var firstStep = codeCheckingService.CheckFirstCode(waitingSecret, code);
        if (firstStep == null)
        {
            await securityJournal.SaveEventNowAsync(SecurityEventType.TwoFactorActivation, SecurityEventResult.Failure, userId, ipAddress);
            return new TwoFactorActivationFinishResult.WrongCode();
        }

        return await SaveThenGiveBackupCodesAsync(userId, waitingSecret, firstStep.Value, ipAddress, cancellationToken);
    }

    // Prépare les codes de secours et le secret chiffré, enregistre le tout avec le premier code noté comme utilisé, puis oublie
    // le secret en attente. Le hachage est lent : il passe avant la lecture du compte, pour que l'écriture suive de près la lecture.
    private async Task<TwoFactorActivationFinishResult> SaveThenGiveBackupCodesAsync(
        Guid userId,
        string waitingSecret,
        long firstStep,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var backupCodes = await backupCodeIssuing.IssueAsync(userId, cancellationToken);
        var encryptedSecret = activationSecrets.EncryptForAccount(waitingSecret, userId);

        var saved = await TrySaveActivationAsync(
            userId,
            encryptedSecret,
            firstStep,
            backupCodes.SavedCodes,
            ipAddress,
            cancellationToken);

        await activationSecrets.ForgetWaitingAsync(userId);

        if (!saved)
        {
            return new TwoFactorActivationFinishResult.ActivationMustRestart();
        }

        return new TwoFactorActivationFinishResult.Activated { BackupCodes = backupCodes.DisplayedCodes };
    }

    // Enregistre l'activation. Si une autre requête a changé le compte, le compte est relu et tout recommence.
    // Renvoie faux si le compte a disparu, s'il vient d'être activé par une autre requête, ou s'il change encore au bout de 10 passages.
    private async Task<bool> TrySaveActivationAsync(
        Guid userId,
        string encryptedSecret,
        long firstStep,
        List<BackupCode> backupCodes,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(
            () => PrepareActivationAsync(userId, encryptedSecret, firstStep, backupCodes, ipAddress, cancellationToken),
            false,
            cancellationToken);
    }

    // Un passage : lit le compte, refuse s'il a disparu ou s'il est déjà activé : un compte ne reçoit jamais 20 codes de secours.
    // Sinon, prépare le secret chiffré avec le premier code noté comme utilisé, les codes de secours et l'événement du journal.
    private async Task<PreparedChanges<bool>> PrepareActivationAsync(
        Guid userId,
        string encryptedSecret,
        long firstStep,
        List<BackupCode> backupCodes,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null || account.IsTwoFactorEnabled)
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        account.ActivateTwoFactor(encryptedSecret, firstStep);
        twoFactorRepository.PrepareBackupCodes(backupCodes);
        securityJournal.PrepareEvent(SecurityEventType.TwoFactorActivation, SecurityEventResult.Success, userId, ipAddress);

        return PreparedChanges<bool>.SaveThenReturn(true);
    }
}
