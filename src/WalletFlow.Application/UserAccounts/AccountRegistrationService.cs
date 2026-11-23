using WalletFlow.Application.Configuration;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.UserAccounts;

// Cas d'utilisation : un visiteur crée un compte (GR Auth, SS §2).
public class AccountRegistrationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IDatabaseUnitOfWork unitOfWork;
    private readonly NewPasswordPolicy newPasswordPolicy;
    private readonly ISecureTokenGenerator tokenGenerator;
    private readonly RegistrationEmailSending emailSending;
    private readonly IAttemptCounter attemptCounter;
    private readonly TimeProvider clock;

    // Reçoit les outils dont l'inscription a besoin.
    public AccountRegistrationService(
        IUserAccountRepository accountRepository,
        IDatabaseUnitOfWork unitOfWork,
        NewPasswordPolicy newPasswordPolicy,
        ISecureTokenGenerator tokenGenerator,
        RegistrationEmailSending emailSending,
        IAttemptCounter attemptCounter,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.unitOfWork = unitOfWork;
        this.newPasswordPolicy = newPasswordPolicy;
        this.tokenGenerator = tokenGenerator;
        this.emailSending = emailSending;
        this.attemptCounter = attemptCounter;
        this.clock = clock;
    }

    // Inscrit un visiteur, qui accepte les CGU et confirme avoir au moins 18 ans. La réponse est la même que l'adresse soit libre,
    // non confirmée ou confirmée, pour ne pas révéler quels comptes existent : seul l'e-mail envoyé change (SS §2).
    public async Task<AccountRegistrationResult> RegisterAsync(
        RegistrationAttempt attempt,
        CancellationToken cancellationToken = default)
    {
        var email = EmailAddressRules.Normalize(attempt.EmailAddress);
        var normalizedPassword = PasswordRules.Normalize(attempt.Password);

        var refusal = FindRuleRefusal(email, normalizedPassword, attempt.AcceptsTerms && attempt.ConfirmsAdult);
        if (refusal != null)
        {
            return refusal;
        }

        // Le refus ne dépend que du mot de passe, avant toute lecture de l'adresse : il ne révèle aucun compte (SS §2).
        if (await newPasswordPolicy.IsBreachedAsync(normalizedPassword, cancellationToken))
        {
            return new AccountRegistrationResult.PasswordBreached();
        }

        // La limite compte les demandes, qu'un compte existe ou non : elle ne révèle donc rien (SS §6).
        if (!(await attemptCounter.TryCountAsync(AttemptLimits.SignupPerEmailAddress, email, cancellationToken)).IsAccepted)
        {
            return new AccountRegistrationResult.TooManyRequests();
        }

        // Le mot de passe est haché dans tous les cas : sinon, une réponse plus rapide
        // révélerait que l'adresse est déjà utilisée.
        var passwordHash = await newPasswordPolicy.HashAsync(normalizedPassword, cancellationToken);

        return await SaveAccountThenSendEmailAsync(email, passwordHash, new TermsAcceptance(TermsOfUse.CurrentVersion, clock.GetUtcNow().UtcDateTime), cancellationToken);
    }

    // Enregistre le compte selon l'état de l'adresse, puis envoie le bon e-mail.
    private async Task<AccountRegistrationResult> SaveAccountThenSendEmailAsync(
        string email,
        string passwordHash,
        TermsAcceptance termsAcceptance,
        CancellationToken cancellationToken = default)
    {
        var existingAccount = await accountRepository.FindByEmailAsync(email, cancellationToken);

        if (existingAccount == null)
        {
            var result = await TrySaveNewAccountThenSendLinkAsync(email, passwordHash, termsAcceptance, cancellationToken);
            if (result != null)
            {
                return result;
            }

            // Une autre inscription vient de prendre la même adresse.
            existingAccount = await accountRepository.FindByEmailAsync(email, cancellationToken);
        }

        if (existingAccount != null && !existingAccount.IsEmailConfirmed)
        {
            var result = await TryReplacePasswordThenSendLinkAsync(existingAccount, passwordHash, termsAcceptance, cancellationToken);
            if (result != null)
            {
                return result;
            }
        }

        // L'adresse est confirmée, ou vient de l'être pendant cette inscription : son mot de passe ne change pas.
        return AnswerSending(await emailSending.TrySendAddressAlreadyUsedAsync(email, cancellationToken), existingAccount?.Id);
    }

    // Enregistre un nouveau compte et envoie son lien. Renvoie null si une autre inscription vient de prendre l'adresse.
    private async Task<AccountRegistrationResult?> TrySaveNewAccountThenSendLinkAsync(
        string email,
        string passwordHash,
        TermsAcceptance termsAcceptance,
        CancellationToken cancellationToken = default)
    {
        var confirmationToken = tokenGenerator.GenerateToken();
        var newAccount = new User(email, passwordHash, termsAcceptance);

        var saved = await accountRepository.TryAddAccountAsync(
            newAccount,
            DefaultCategories.CreateForUser(newAccount.Id),
            CreateConfirmationToken(confirmationToken, newAccount.Id),
            cancellationToken);

        if (!saved)
        {
            return null;
        }

        return await SendConfirmationEmailAsync(email, confirmationToken, newAccount.Id, cancellationToken);
    }

    // Remplace le mot de passe d'un compte non confirmé, avec l'acceptation des CGU qui vient d'être donnée, et envoie un nouveau
    // lien (GR Auth). Renvoie null si le compte vient d'être confirmé ou effacé : rien n'a alors changé.
    private async Task<AccountRegistrationResult?> TryReplacePasswordThenSendLinkAsync(
        User account,
        string passwordHash,
        TermsAcceptance termsAcceptance,
        CancellationToken cancellationToken = default)
    {
        var confirmationToken = tokenGenerator.GenerateToken();

        account.ReplacePasswordHash(passwordHash);
        account.AcceptTerms(termsAcceptance);
        await accountRepository.PrepareConfirmationTokenReplacementAsync(
            CreateConfirmationToken(confirmationToken, account.Id),
            cancellationToken);

        // L'enregistrement contrôle que le compte n'est toujours pas confirmé : le mot de passe d'un compte déjà actif n'est jamais remplacé.
        var saved = await unitOfWork.TrySaveChangesAsync(cancellationToken);

        if (!saved)
        {
            return null;
        }

        return await SendConfirmationEmailAsync(account.Email, confirmationToken, account.Id, cancellationToken);
    }

    // Vérifie le format de l'adresse, les règles du mot de passe et l'acceptation des CGU, côté serveur (SS §5).
    // Renvoie null si la demande respecte toutes les règles.
    private static AccountRegistrationResult.RefusedByRules? FindRuleRefusal(
        string email,
        string normalizedPassword,
        bool termsAccepted)
    {
        var isEmailInvalid = !EmailAddressRules.IsValid(email);
        var isPasswordInvalid = !PasswordRules.IsValid(normalizedPassword);

        if (!isEmailInvalid && !isPasswordInvalid && termsAccepted)
        {
            return null;
        }

        return new AccountRegistrationResult.RefusedByRules
        {
            IsEmailInvalid = isEmailInvalid,
            IsPasswordInvalid = isPasswordInvalid,
            AreTermsRefused = !termsAccepted
        };
    }

    // Crée le jeton de confirmation d'un compte : seule son empreinte ira en base (SS §2).
    private EmailToken CreateConfirmationToken(GeneratedSecureToken confirmationToken, Guid accountId)
    {
        return new EmailToken(
            EmailTokenType.SignupConfirmation,
            confirmationToken.Hash,
            clock.GetUtcNow().UtcDateTime + EmailTokenValidityDurations.SignupConfirmationLink,
            accountId);
    }

    // Envoie au visiteur l'e-mail qui contient le lien de confirmation.
    private async Task<AccountRegistrationResult> SendConfirmationEmailAsync(
        string email,
        GeneratedSecureToken confirmationToken,
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        return AnswerSending(await emailSending.TrySendConfirmationAsync(email, confirmationToken.Token, cancellationToken), accountId);
    }

    // Répond selon l'envoi de l'e-mail. S'il n'a pas pu partir, le visiteur est invité à réessayer : le compte reste non confirmé,
    // et une nouvelle inscription enverra un nouveau lien (GR Auth).
    private static AccountRegistrationResult AnswerSending(bool isSent, Guid? accountId)
    {
        return isSent ? new AccountRegistrationResult.Accepted() : new AccountRegistrationResult.EmailCouldNotBeSent { UserId = accountId };
    }
}
