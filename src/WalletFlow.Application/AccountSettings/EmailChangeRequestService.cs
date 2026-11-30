using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.AccountSettings;

// Cas d'utilisation : l'utilisateur connecté demande à changer son adresse e-mail (GR Compte, SS §2).
// La réponse est la même que la nouvelle adresse soit libre ou déjà utilisée : les e-mails partent en arrière-plan,
// et ni leur contenu ni leur temps d'envoi n'apparaissent dans la réponse. L'adresse ne change qu'à la confirmation.
public class EmailChangeRequestService
{
    private readonly DatabaseChangesSavingService savingService;
    private readonly AccountIdentityCheckingService identityChecking;
    private readonly IAttemptCounter attemptCounter;
    private readonly IEmailRequestRepository emailRequests;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la demande a besoin.
    public EmailChangeRequestService(
        DatabaseChangesSavingService savingService,
        AccountIdentityCheckingService identityChecking,
        IAttemptCounter attemptCounter,
        IEmailRequestRepository emailRequests,
        TimeProvider clock)
    {
        this.savingService = savingService;
        this.identityChecking = identityChecking;
        this.attemptCounter = attemptCounter;
        this.emailRequests = emailRequests;
        this.clock = clock;
    }

    // Vérifie la nouvelle adresse, l'identité et la limite, puis confie les e-mails à la file.
    public async Task<EmailChangeRequestResult> RequestAsync(EmailChangeAttempt attempt, CancellationToken cancellationToken = default)
    {
        var newEmail = EmailAddressRules.Normalize(attempt.NewEmail);
        if (!EmailAddressRules.IsValid(newEmail))
        {
            return new EmailChangeRequestResult.InvalidEmailAddress();
        }

        var account = await identityChecking.FindAccountAsync(attempt.UserId, cancellationToken);
        if (account == null)
        {
            return new EmailChangeRequestResult.WrongPassword();
        }

        // C'est déjà l'adresse du compte : le dire ne révèle rien, l'utilisateur la connaît.
        if (account.Email == newEmail)
        {
            return new EmailChangeRequestResult.SameEmailAddress();
        }

        var check = await identityChecking.CheckAsync(account, attempt.Password, attempt.Code, SecurityEventType.EmailChange, attempt.IpAddress, cancellationToken);
        if (check.IsLimitReached)
        {
            return new EmailChangeRequestResult.TooManyPasswordChecks();
        }

        if (check.Identity is not CheckedIdentity identity)
        {
            return AnswerRefusal(check.IsTwoFactorEnabled);
        }

        // La limite par adresse ne compte que les demandes du propriétaire du compte : une session volée ne peut pas l'épuiser (SS §6).
        if (!(await attemptCounter.TryCountAsync(AttemptLimits.EmailChangePerNewAddress, newEmail, cancellationToken)).IsAccepted)
        {
            return new EmailChangeRequestResult.TooManyRequests();
        }

        if (!await savingService.SaveWithRetriesAsync(() => PrepareRequestAsync(identity, newEmail, cancellationToken), false, cancellationToken))
        {
            await identityChecking.RecordRefusalAsync(identity, SecurityEventType.EmailChange);
            return AnswerRefusal(identity.IsTwoFactorEnabled);
        }

        return new EmailChangeRequestResult.RequestAccepted();
    }

    // Un passage : prépare l'usage du code s'il en a servi un, sur le compte relu et inchangé, puis l'entrée de la demande dans
    // la file d'e-mails : le code n'est dépensé que si la demande entre dans la file.
    private async Task<PreparedChanges<bool>> PrepareRequestAsync(CheckedIdentity identity, string newEmail, CancellationToken cancellationToken = default)
    {
        if (!await identityChecking.TryPrepareCodeUseAloneAsync(identity, cancellationToken))
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        emailRequests.PrepareRequest(EmailRequest.ForEmailChange(identity.UserId, newEmail, clock.GetUtcNow().UtcDateTime));

        return PreparedChanges<bool>.SaveThenReturn(true);
    }

    // Avec la double authentification, un mauvais mot de passe et un mauvais code reçoivent le même refus.
    private static EmailChangeRequestResult AnswerRefusal(bool isTwoFactorEnabled)
    {
        return isTwoFactorEnabled ? new EmailChangeRequestResult.WrongPasswordOrCode() : new EmailChangeRequestResult.WrongPassword();
    }
}
