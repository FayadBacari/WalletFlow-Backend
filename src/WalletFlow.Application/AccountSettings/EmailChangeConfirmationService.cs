using System.Net;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.AccountSettings;

// Cas d'utilisation : l'utilisateur confirme sa nouvelle adresse avec le lien reçu et son mot de passe (GR Compte, SS §2).
// Le lien prouve la boîte mail, le mot de passe prouve le compte : une faute de frappe dans l'adresse ne donne pas le compte à un inconnu.
// Tant que la nouvelle adresse n'est pas confirmée, l'ancienne reste valable.
public class EmailChangeConfirmationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly SecurityJournalService securityJournal;
    private readonly IPasswordHasher passwordHasher;
    private readonly ISecureTokenGenerator tokenGenerator;
    private readonly IEmailRequestRepository emailRequests;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la confirmation a besoin.
    public EmailChangeConfirmationService(
        IUserAccountRepository accountRepository,
        DatabaseChangesSavingService savingService,
        SecurityJournalService securityJournal,
        IPasswordHasher passwordHasher,
        ISecureTokenGenerator tokenGenerator,
        IEmailRequestRepository emailRequests,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.savingService = savingService;
        this.securityJournal = securityJournal;
        this.passwordHasher = passwordHasher;
        this.tokenGenerator = tokenGenerator;
        this.emailRequests = emailRequests;
        this.clock = clock;
    }

    // Change l'adresse si le lien est encore valable et si le mot de passe est le bon. Un mauvais mot de passe ne consomme pas le
    // lien, mais chaque essai compte, avant même la vérification : un lien n'en permet que 5 (DD §4.2). Celui qui reçoit le lien
    // par une faute de frappe dans l'adresse ne peut donc pas essayer des mots de passe pendant toute sa validité.
    // L'ancienne adresse est prévenue en arrière-plan, par un e-mail qui n'entre dans la file qu'avec le changement (GR Compte).
    public async Task<EmailChangeConfirmationResult> ConfirmAsync(string linkToken, string password, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        var tokenHash = tokenGenerator.HashToken(linkToken);

        // L'essai compte même si le client raccroche : il ne peut pas essayer plus de 5 mots de passe en abandonnant ses requêtes.
        var attempt = await savingService.SaveWithRetriesAsync(
            () => PrepareTryAsync(tokenHash, CancellationToken.None),
            null,
            CancellationToken.None);

        if (attempt == null)
        {
            return new EmailChangeConfirmationResult.LinkNoLongerValid();
        }

        var normalizedPassword = PasswordRules.Normalize(password);

        if (!await passwordHasher.VerifyAsync(normalizedPassword, attempt.PasswordHash, cancellationToken))
        {
            await securityJournal.SaveEventNowAsync(SecurityEventType.EmailChange, SecurityEventResult.Failure, attempt.AccountId, ipAddress);
            return new EmailChangeConfirmationResult.WrongPassword();
        }

        return await savingService.SaveWithRetriesAsync(
            () => PrepareNewEmailAsync(tokenHash, attempt.PasswordHash, ipAddress, cancellationToken),
            new EmailChangeConfirmationResult.LinkNoLongerValid(),
            cancellationToken);
    }

    // Un passage : lit le lien et son compte, les vérifie, puis compte l'essai. Le lien est réécrit avec sa version : de deux
    // essais simultanés, le second échoue, relit le lien, et compte après le premier. Renvoie null si le lien ne vaut plus, ou s'il
    // a fait ses 5 essais.
    private async Task<PreparedChanges<PasswordTry?>> PrepareTryAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var token = await FindUsableTokenAsync(tokenHash, cancellationToken);
        if (token == null || !token.HasPasswordTriesLeft())
        {
            return PreparedChanges<PasswordTry?>.NothingToSave(null);
        }

        var account = await accountRepository.FindByIdAsync(token.UserId, cancellationToken);
        if (account == null || !account.IsEmailConfirmed)
        {
            return PreparedChanges<PasswordTry?>.NothingToSave(null);
        }

        token.CountPasswordTry();

        return PreparedChanges<PasswordTry?>.SaveThenReturn(new PasswordTry(account.Id, account.PasswordHash));
    }

    // Un passage : relit le lien et son compte, les vérifie, puis prépare la nouvelle adresse, le lien utilisé, l'effacement
    // des liens de récupération, de déblocage et de désactivation de la double authentification partis vers l'ancienne adresse
    // (SS §2), l'événement du journal,
    // et l'avis à l'adresse que le compte quitte. Le 5e essai peut réussir : le lien n'a alors plus d'essai, mais il n'a pas
    // encore servi.
    private async Task<PreparedChanges<EmailChangeConfirmationResult>> PrepareNewEmailAsync(
        string tokenHash,
        string checkedPasswordHash,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var token = await FindUsableTokenAsync(tokenHash, cancellationToken);
        if (token == null || token.NewEmail == null)
        {
            return PreparedChanges<EmailChangeConfirmationResult>.NothingToSave(new EmailChangeConfirmationResult.LinkNoLongerValid());
        }

        var account = await accountRepository.FindByIdAsync(token.UserId, cancellationToken);
        if (account == null
            || !account.IsEmailConfirmed
            || account.PasswordHash != checkedPasswordHash)
        {
            return PreparedChanges<EmailChangeConfirmationResult>.NothingToSave(new EmailChangeConfirmationResult.LinkNoLongerValid());
        }

        // Le premier compte qui confirme une adresse la garde : un autre compte l'a peut-être prise depuis la demande.
        if (await accountRepository.FindByEmailAsync(token.NewEmail, cancellationToken) != null)
        {
            return PreparedChanges<EmailChangeConfirmationResult>.NothingToSave(new EmailChangeConfirmationResult.EmailAlreadyUsed());
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var oldEmail = account.Email;

        account.ReplaceEmail(token.NewEmail);
        token.MarkAsUsed(now);
        await accountRepository.PrepareOldAddressLinksRemovalAsync(account.Id, cancellationToken);
        securityJournal.PrepareEvent(SecurityEventType.EmailChange, SecurityEventResult.Success, account.Id, ipAddress);
        emailRequests.PrepareRequest(EmailRequest.ForEmailChangedNotice(account.Id, oldEmail, now));

        return PreparedChanges<EmailChangeConfirmationResult>.SaveThenReturn(new EmailChangeConfirmationResult.EmailChanged());
    }

    // Cherche le jeton du lien. Renvoie null s'il n'existe pas, s'il a déjà servi ou s'il a expiré.
    private async Task<EmailToken?> FindUsableTokenAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var token = await accountRepository.FindTokenAsync(tokenHash, EmailTokenType.EmailChange, cancellationToken);

        if (token == null || !token.CanBeUsedAt(clock.GetUtcNow().UtcDateTime))
        {
            return null;
        }

        return token;
    }

    // Un essai compté : le compte du lien et le mot de passe à vérifier.
    private sealed record PasswordTry(Guid AccountId, string PasswordHash);
}
