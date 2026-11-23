using System.Net;
using WalletFlow.Application.Security;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.AccountSettings;

// La séquence commune des actions sensibles (GR Compte, SS §2) : changer de mot de passe ou d'adresse, télécharger ses données,
// supprimer son compte. Elle vérifie que la personne connectée est bien le propriétaire du compte : le mot de passe actuel, puis
// un code si la double authentification est activée. Une session volée ne suffit donc pas. Elle note chaque refus au journal.
// Puis, dans le passage qui enregistre l'action, elle relit le compte, vérifie qu'il n'a changé ni de mot de passe ni de secret
// depuis la vérification, et prépare l'usage du code : le code n'est dépensé que si l'action est enregistrée.
public class AccountIdentityCheckingService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly SessionPasswordCheck passwordCheck;
    private readonly TwoFactorCodeCheckingService codeCheckingService;
    private readonly TwoFactorRecheck twoFactorRecheck;
    private readonly SecurityJournalService securityJournal;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la vérification a besoin.
    public AccountIdentityCheckingService(
        IUserAccountRepository accountRepository,
        SessionPasswordCheck passwordCheck,
        TwoFactorCodeCheckingService codeCheckingService,
        TwoFactorRecheck twoFactorRecheck,
        SecurityJournalService securityJournal,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.passwordCheck = passwordCheck;
        this.codeCheckingService = codeCheckingService;
        this.twoFactorRecheck = twoFactorRecheck;
        this.securityJournal = securityJournal;
        this.clock = clock;
    }

    // Lit le compte de la personne connectée. Renvoie null s'il n'existe plus.
    public async Task<User?> FindAccountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await accountRepository.FindByIdAsync(userId, cancellationToken);
    }

    // Vérifie le mot de passe, puis le code : un mauvais mot de passe ne consomme donc pas le code. Les mauvais mots de passe saisis
    // ici ne comptent pas pour le blocage du compte (SS §2), mais ont leur plafond par compte (voir SessionPasswordCheck). Chaque
    // refus est noté au journal, sous l'événement de l'action ; un compte qui a fait ses vérifications de l'heure n'est pas noté,
    // puisque rien n'a été vérifié.
    public async Task<AccountIdentityCheckResult> CheckAsync(
        User account,
        string password,
        string? code,
        SecurityEventType journaledAs,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        // Lus avant la vérification : l'enregistrement contrôlera que le mot de passe et le secret vérifiés sont toujours les bons,
        // même si une autre requête les change pendant le calcul.
        var identity = new CheckedIdentity
        {
            UserId = account.Id,
            CheckedPasswordHash = account.PasswordHash,
            CheckedTotpSecret = account.EncryptedTotpSecret,
            IsTwoFactorEnabled = account.IsTwoFactorEnabled,
            IpAddress = ipAddress
        };

        var passwordOutcome = await passwordCheck.CheckAsync(account.Id, password, identity.CheckedPasswordHash, cancellationToken);

        if (passwordOutcome == SessionPasswordCheckOutcome.TooManyChecks)
        {
            return new AccountIdentityCheckResult { IsLimitReached = true, IsTwoFactorEnabled = identity.IsTwoFactorEnabled };
        }

        if (passwordOutcome == SessionPasswordCheckOutcome.Wrong)
        {
            return await RefuseAsync(identity, journaledAs);
        }

        if (!identity.IsTwoFactorEnabled)
        {
            return new AccountIdentityCheckResult { Identity = identity };
        }

        if (string.IsNullOrEmpty(code))
        {
            return await RefuseAsync(identity, journaledAs);
        }

        var codeCheck = await codeCheckingService.CheckAsync(account, code, cancellationToken);

        if (!codeCheck.IsCodeValid)
        {
            return await RefuseAsync(identity, journaledAs);
        }

        return new AccountIdentityCheckResult
        {
            Identity = new CheckedIdentity
            {
                UserId = identity.UserId,
                CheckedPasswordHash = identity.CheckedPasswordHash,
                CheckedTotpSecret = identity.CheckedTotpSecret,
                IsTwoFactorEnabled = true,
                IpAddress = ipAddress,
                BackupCodeId = codeCheck.BackupCodeId,
                AuthenticatorStep = codeCheck.AuthenticatorStep
            },
            IsTwoFactorEnabled = true
        };
    }

    // Relit le compte dans le passage qui enregistre l'action, s'il n'a changé ni de mot de passe ni de secret depuis la
    // vérification. Renvoie null sinon : une récupération, un changement de mot de passe ou une désactivation est passé entre-temps.
    // Un secret seulement rechiffré par la tâche de rotation reste le même (voir TwoFactorRecheck.IsSameSecret).
    public async Task<User?> FindUnchangedAccountAsync(CheckedIdentity identity, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(identity.UserId, cancellationToken);

        if (account == null
            || account.PasswordHash != identity.CheckedPasswordHash
            || !twoFactorRecheck.IsSameSecret(account.Id, identity.CheckedTotpSecret, account.EncryptedTotpSecret))
        {
            return null;
        }

        return account;
    }

    // Prépare l'usage du code reconnu, s'il y en a un, sur le compte relu par le passage (voir TwoFactorRecheck). Renvoie faux si
    // le code ne peut plus servir : rien n'est alors préparé.
    public async Task<bool> TryPrepareCodeUseAsync(User account, CheckedIdentity identity, CancellationToken cancellationToken = default)
    {
        return await twoFactorRecheck.TryPrepareCodeUseAsync(
            account,
            identity.BackupCodeId,
            identity.AuthenticatorStep,
            clock.GetUtcNow().UtcDateTime,
            cancellationToken);
    }

    // Pour une action qui n'écrit rien dans le compte : si un code a servi, relit le compte, vérifie qu'il n'a pas changé, prépare
    // l'usage du code, et fait contrôler le compte à l'enregistrement, même s'il ne change pas. Sans code, ne fait rien. Renvoie
    // faux si le compte a changé ou si le code ne peut plus servir.
    public async Task<bool> TryPrepareCodeUseAloneAsync(CheckedIdentity identity, CancellationToken cancellationToken = default)
    {
        if (!identity.UsesCode)
        {
            return true;
        }

        var account = await FindUnchangedAccountAsync(identity, cancellationToken);

        if (account == null || !await TryPrepareCodeUseAsync(account, identity, cancellationToken))
        {
            return false;
        }

        accountRepository.PrepareUnchangedCheck(account);
        return true;
    }

    // Note au journal le refus d'une action vérifiée dont l'enregistrement n'a pas pu se faire : le compte a changé, ou le code ne
    // sert plus.
    public async Task RecordRefusalAsync(CheckedIdentity identity, SecurityEventType journaledAs)
    {
        await securityJournal.SaveEventNowAsync(journaledAs, SecurityEventResult.Failure, identity.UserId, identity.IpAddress);
    }

    // Note le refus au journal, et le rend.
    private async Task<AccountIdentityCheckResult> RefuseAsync(CheckedIdentity identity, SecurityEventType journaledAs)
    {
        await RecordRefusalAsync(identity, journaledAs);

        return new AccountIdentityCheckResult { IsTwoFactorEnabled = identity.IsTwoFactorEnabled };
    }
}
