using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.UserAccounts;

// Cas d'utilisation : un visiteur crée un compte (GR Auth, SS §2). Son e-mail part ensuite par la file, comme tous les
// autres : la réponse n'attend pas le serveur d'e-mails, et sa durée ne dépend pas de lui.
public class AccountRegistrationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly DatabaseChangesSavingService savingService;
    private readonly NewPasswordPolicy newPasswordPolicy;
    private readonly IAttemptCounter attemptCounter;
    private readonly TimeProvider clock;

    // Reçoit les outils dont l'inscription a besoin.
    public AccountRegistrationService(
        IUserAccountRepository accountRepository,
        IEmailRequestRepository emailRequests,
        DatabaseChangesSavingService savingService,
        NewPasswordPolicy newPasswordPolicy,
        IAttemptCounter attemptCounter,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.emailRequests = emailRequests;
        this.savingService = savingService;
        this.newPasswordPolicy = newPasswordPolicy;
        this.attemptCounter = attemptCounter;
        this.clock = clock;
    }

    // Inscrit un visiteur, qui accepte les CGU et confirme avoir au moins 18 ans. La réponse est la même que l'adresse soit libre,
    // non confirmée ou confirmée, pour ne pas révéler quels comptes existent : seul l'e-mail mis dans la file change (SS §2).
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
        var now = clock.GetUtcNow().UtcDateTime;

        return await savingService.SaveWithRetriesAsync(
            () => PrepareRegistrationAsync(email, passwordHash, new TermsAcceptance(TermsOfUse.CurrentVersion, now), now, cancellationToken),
            new AccountRegistrationResult.NotSaved(),
            cancellationToken);
    }

    // Un passage : lit l'état de l'adresse, puis prépare le compte et l'e-mail qui lui revient, enregistrés ensemble. Si une autre
    // requête prend l'adresse, confirme ou efface le compte au même instant, l'enregistrement échoue, et le passage suivant relit
    // l'adresse dans son nouvel état.
    private async Task<PreparedChanges<AccountRegistrationResult>> PrepareRegistrationAsync(
        string email,
        string passwordHash,
        TermsAcceptance termsAcceptance,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        var existingAccount = await accountRepository.FindByEmailAsync(email, cancellationToken);

        if (existingAccount == null)
        {
            // Une adresse libre : le compte, ses catégories et la demande de son lien.
            var newAccount = new User(email, passwordHash, termsAcceptance);
            accountRepository.PrepareNewAccount(newAccount, DefaultCategories.CreateForUser(newAccount.Id));
            emailRequests.PrepareRequest(EmailRequest.ForSignupConfirmationLink(newAccount.Id, now));
        }
        else if (!existingAccount.IsEmailConfirmed)
        {
            // Une adresse non confirmée : le mot de passe et l'acceptation des CGU sont remplacés, l'ancien lien ne marche plus,
            // et un nouveau lien partira à la place de celui qui attendait encore (GR Auth). L'enregistrement contrôle que le
            // compte n'est toujours pas confirmé : le mot de passe d'un compte déjà actif n'est jamais remplacé.
            existingAccount.ReplacePasswordHash(passwordHash);
            existingAccount.AcceptTerms(termsAcceptance);
            await accountRepository.PrepareConfirmationLinksRemovalAsync(existingAccount.Id, cancellationToken);
            await emailRequests.PrepareWaitingSignupLinksRemovalAsync(existingAccount.Id, cancellationToken);
            emailRequests.PrepareRequest(EmailRequest.ForSignupConfirmationLink(existingAccount.Id, now));
        }
        else
        {
            // Une adresse confirmée : son compte ne change pas, et son propriétaire est seulement prévenu.
            emailRequests.PrepareRequest(EmailRequest.ForSignupAttemptNotice(existingAccount.Id, now));
        }

        return PreparedChanges<AccountRegistrationResult>.SaveThenReturn(new AccountRegistrationResult.Accepted());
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
}
