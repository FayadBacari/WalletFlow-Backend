using System.Net;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Cas d'utilisation : un utilisateur connecté désactive la double authentification avec son mot de passe et un code (GR Auth, SS §2).
// Le code peut être un code de secours : c'est le seul moyen de changer de téléphone après en avoir perdu un.
// La désactivation envoie l'alerte de sécurité qui l'annonce (GR Notif). Les codes de secours sont alors effacés : un code
// de secours qui a servi ici n'envoie pas sa propre alerte, la désactivation dit déjà tout.
public class TwoFactorDeactivationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly SecurityJournalService securityJournal;
    private readonly SessionPasswordCheck passwordCheck;
    private readonly TwoFactorCodeCheckingService codeCheckingService;
    private readonly TwoFactorRemoval twoFactorRemoval;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la désactivation a besoin.
    public TwoFactorDeactivationService(
        IUserAccountRepository accountRepository,
        DatabaseChangesSavingService savingService,
        SecurityJournalService securityJournal,
        SessionPasswordCheck passwordCheck,
        TwoFactorCodeCheckingService codeCheckingService,
        TwoFactorRemoval twoFactorRemoval,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.savingService = savingService;
        this.securityJournal = securityJournal;
        this.passwordCheck = passwordCheck;
        this.codeCheckingService = codeCheckingService;
        this.twoFactorRemoval = twoFactorRemoval;
        this.clock = clock;
    }

    // Vérifie le mot de passe puis le code : un mauvais mot de passe ne consomme donc pas le code. Si tout est bon, désactive.
    public async Task<TwoFactorDeactivationResult> DeactivateAsync(
        Guid userId,
        string password,
        string code,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null || !account.IsTwoFactorEnabled)
        {
            return new TwoFactorDeactivationResult.TwoFactorNotEnabled();
        }

        var passwordHash = account.PasswordHash;
        var encryptedTotpSecret = account.EncryptedTotpSecret;
        var passwordOutcome = await passwordCheck.CheckAsync(account.Id, password, passwordHash, cancellationToken);

        if (passwordOutcome == SessionPasswordCheckOutcome.TooManyChecks)
        {
            return new TwoFactorDeactivationResult.TooManyPasswordChecks();
        }

        if (passwordOutcome == SessionPasswordCheckOutcome.Wrong)
        {
            return await RefuseAsync(userId, ipAddress, cancellationToken);
        }

        var codeCheck = await codeCheckingService.CheckAsync(account, code, cancellationToken);

        if (!codeCheck.IsCodeValid)
        {
            return await RefuseAsync(userId, ipAddress, cancellationToken);
        }

        return await SaveDeactivationAsync(userId, passwordHash, encryptedTotpSecret, codeCheck.AuthenticatorStep, ipAddress, cancellationToken);
    }

    // Enregistre la désactivation. Si une autre requête a changé le compte, le compte est relu et tout recommence.
    // Si le compte change encore au bout de 10 passages, la désactivation est refusée.
    private async Task<TwoFactorDeactivationResult> SaveDeactivationAsync(
        Guid userId,
        string passwordHash,
        string? encryptedTotpSecret,
        long? authenticatorStep,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var result = await savingService.SaveWithRetriesAsync<TwoFactorDeactivationResult?>(
            () => PrepareDeactivationAsync(userId, passwordHash, encryptedTotpSecret, authenticatorStep, ipAddress, cancellationToken),
            null,
            cancellationToken);

        if (result == null)
        {
            return await RefuseAsync(userId, ipAddress, cancellationToken);
        }

        return result;
    }

    // Un passage : lit le compte et vérifie que le mot de passe et le secret qui viennent d'être contrôlés sont encore les bons,
    // car une récupération a pu passer entre-temps, et que le code de l'application n'a pas servi entre-temps à une autre
    // requête (SS §2). Puis prépare le secret oublié, les codes de secours effacés, l'événement du journal et l'alerte :
    // l'alerte n'entre dans la file qu'avec la désactivation.
    private async Task<PreparedChanges<TwoFactorDeactivationResult?>> PrepareDeactivationAsync(
        Guid userId,
        string passwordHash,
        string? encryptedTotpSecret,
        long? authenticatorStep,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null || !account.IsTwoFactorEnabled)
        {
            return PreparedChanges<TwoFactorDeactivationResult?>.NothingToSave(new TwoFactorDeactivationResult.TwoFactorNotEnabled());
        }

        if (account.PasswordHash != passwordHash
            || account.EncryptedTotpSecret != encryptedTotpSecret
            || (authenticatorStep is long step && !account.CanUseAuthenticatorStep(step)))
        {
            return PreparedChanges<TwoFactorDeactivationResult?>.NothingToSave(await RefuseAsync(userId, ipAddress, cancellationToken));
        }

        await twoFactorRemoval.PrepareAsync(account, clock.GetUtcNow().UtcDateTime, cancellationToken);
        securityJournal.PrepareEvent(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Success, userId, ipAddress);

        return PreparedChanges<TwoFactorDeactivationResult?>.SaveThenReturn(new TwoFactorDeactivationResult.TwoFactorDeactivated());
    }

    // Note le refus dans le journal, et donne le même refus pour un mauvais mot de passe et pour un mauvais code.
    private async Task<TwoFactorDeactivationResult> RefuseAsync(Guid userId, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        await securityJournal.SaveEventNowAsync(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Failure, userId, ipAddress);

        return new TwoFactorDeactivationResult.WrongPasswordOrCode();
    }
}
