using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.UserAccounts;

// Cas d'utilisation : un visiteur confirme son adresse avec le lien reçu et son mot de passe (GR Auth, SS §2).
// Il faut avoir à la fois la boîte mail et le mot de passe : ouvrir le lien seul n'active rien. Chaque essai du mot de passe
// compte, avant même la vérification : un lien n'en permet que 5 (DD §4.2).
public class AccountConfirmationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly IPasswordHasher passwordHasher;
    private readonly ISecureTokenGenerator tokenGenerator;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la confirmation a besoin.
    public AccountConfirmationService(
        IUserAccountRepository accountRepository,
        DatabaseChangesSavingService savingService,
        IPasswordHasher passwordHasher,
        ISecureTokenGenerator tokenGenerator,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.savingService = savingService;
        this.passwordHasher = passwordHasher;
        this.tokenGenerator = tokenGenerator;
        this.clock = clock;
    }

    // Confirme le compte si le lien est encore valable, s'il lui reste des essais, et si le mot de passe est le bon. Un mauvais mot
    // de passe ne consomme pas le lien, mais use un de ses essais.
    public async Task<AccountConfirmationResult> ConfirmAsync(
        string linkToken,
        string password,
        CancellationToken cancellationToken = default)
    {
        var tokenHash = tokenGenerator.HashToken(linkToken);

        // L'essai compte même si le client raccroche : il ne peut pas essayer plus de 5 mots de passe en abandonnant ses requêtes.
        var attempt = await savingService.SaveWithRetriesAsync(
            () => PrepareTryAsync(tokenHash, CancellationToken.None),
            null,
            CancellationToken.None);

        if (attempt == null)
        {
            return new AccountConfirmationResult.LinkNoLongerValid();
        }

        if (!await passwordHasher.VerifyAsync(PasswordRules.Normalize(password), attempt.PasswordHash, cancellationToken))
        {
            return new AccountConfirmationResult.WrongPassword();
        }

        return await savingService.SaveWithRetriesAsync(
            () => PrepareConfirmationAsync(tokenHash, attempt.PasswordHash, cancellationToken),
            new AccountConfirmationResult.LinkNoLongerValid(),
            cancellationToken);
    }

    // Un passage : lit le lien et son compte, les vérifie, puis compte l'essai. Le lien est réécrit avec sa version : de deux
    // essais simultanés, le second échoue, relit le lien, et compte après le premier. Renvoie null si le lien ne vaut plus, s'il a
    // fait ses 5 essais, ou si le compte est déjà confirmé.
    private async Task<PreparedChanges<PasswordTry?>> PrepareTryAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var token = await FindUsableTokenAsync(tokenHash, cancellationToken);
        if (token == null || !token.HasPasswordTriesLeft())
        {
            return PreparedChanges<PasswordTry?>.NothingToSave(null);
        }

        var account = await accountRepository.FindByIdAsync(token.UserId, cancellationToken);
        if (account == null || account.IsEmailConfirmed)
        {
            return PreparedChanges<PasswordTry?>.NothingToSave(null);
        }

        token.CountPasswordTry();

        return PreparedChanges<PasswordTry?>.SaveThenReturn(new PasswordTry(account.PasswordHash));
    }

    // Un passage : relit le lien et son compte, et vérifie que rien n'a changé depuis l'essai. Une nouvelle inscription a pu
    // remplacer ce lien et le mot de passe pendant la vérification : le lien n'est alors plus trouvé, et rien n'est modifié.
    // Le 5e essai peut réussir : le lien n'a alors plus d'essai, mais il n'a pas encore servi.
    private async Task<PreparedChanges<AccountConfirmationResult>> PrepareConfirmationAsync(
        string tokenHash,
        string checkedPasswordHash,
        CancellationToken cancellationToken = default)
    {
        var token = await FindUsableTokenAsync(tokenHash, cancellationToken);
        if (token == null)
        {
            return PreparedChanges<AccountConfirmationResult>.NothingToSave(new AccountConfirmationResult.LinkNoLongerValid());
        }

        var account = await accountRepository.FindByIdAsync(token.UserId, cancellationToken);
        if (account == null || account.IsEmailConfirmed || account.PasswordHash != checkedPasswordHash)
        {
            return PreparedChanges<AccountConfirmationResult>.NothingToSave(new AccountConfirmationResult.LinkNoLongerValid());
        }

        account.ConfirmEmail();
        token.MarkAsUsed(clock.GetUtcNow().UtcDateTime);

        return PreparedChanges<AccountConfirmationResult>.SaveThenReturn(new AccountConfirmationResult.AccountConfirmed());
    }

    // Cherche le jeton du lien. Renvoie null s'il n'existe pas, s'il a déjà servi ou s'il a expiré.
    private async Task<EmailToken?> FindUsableTokenAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var token = await accountRepository.FindTokenAsync(tokenHash, EmailTokenType.SignupConfirmation, cancellationToken);

        if (token == null || !token.CanBeUsedAt(clock.GetUtcNow().UtcDateTime))
        {
            return null;
        }

        return token;
    }

    // Un essai compté : le mot de passe à vérifier.
    private sealed record PasswordTry(string PasswordHash);
}
