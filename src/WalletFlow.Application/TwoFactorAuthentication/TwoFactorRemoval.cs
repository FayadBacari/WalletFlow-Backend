using WalletFlow.Application.Emails;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Retire la double authentification d'un compte, par l'utilisateur ou par le lien du support (GR Auth, GR Notif) : le secret et le
// pas du dernier code s'effacent, les codes de secours aussi, et l'alerte de sécurité part avec le changement. Rien n'est écrit
// tout de suite : tout part avec l'enregistrement du passage de l'appelant.
public class TwoFactorRemoval
{
    private readonly ITwoFactorAuthenticationRepository twoFactorRepository;
    private readonly IEmailRequestRepository emailRequests;

    // Reçoit l'accès aux codes de secours et la file d'e-mails.
    public TwoFactorRemoval(ITwoFactorAuthenticationRepository twoFactorRepository, IEmailRequestRepository emailRequests)
    {
        this.twoFactorRepository = twoFactorRepository;
        this.emailRequests = emailRequests;
    }

    // Prépare le retrait sur le compte relu par le passage, avec l'alerte datée de ce moment.
    public async Task PrepareAsync(User account, DateTime now, CancellationToken cancellationToken = default)
    {
        account.DeactivateTwoFactor();
        await twoFactorRepository.PrepareBackupCodesRemovalAsync(account.Id, cancellationToken);
        emailRequests.PrepareRequest(EmailRequest.ForTwoFactorDeactivation(account.Id, now));
    }
}
