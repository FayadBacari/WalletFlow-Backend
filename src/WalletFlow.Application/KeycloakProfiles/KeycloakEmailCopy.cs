using System.Net;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// La copie en base de l'adresse d'un compte Keycloak (décision D9). Keycloak garde l'adresse et fait confirmer la nouvelle par
// un lien ; l'API recopie la nouvelle dès qu'un jeton la montre, et chaque nuit pour ceux qui n'ouvrent pas l'application. Comme
// après un changement d'adresse du site, l'ancienne adresse est prévenue (GR Compte), les liens partis vers elle ne marchent
// plus (SS §2), et le journal de sécurité note le changement.
public class KeycloakEmailCopy
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly SecurityJournalService securityJournal;

    // Reçoit l'accès aux comptes, la file d'e-mails et le journal de sécurité.
    public KeycloakEmailCopy(IUserAccountRepository accountRepository, IEmailRequestRepository emailRequests, SecurityJournalService securityJournal)
    {
        this.accountRepository = accountRepository;
        this.emailRequests = emailRequests;
        this.securityJournal = securityJournal;
    }

    // Prépare la nouvelle copie si Keycloak donne une autre adresse, confirmée et valable pour l'API. Renvoie vrai si la copie
    // change. Une adresse pas encore confirmée, absente ou refusée par les règles de l'API laisse l'ancienne copie.
    public async Task<bool> PrepareUpdateAsync(
        User profile,
        string? keycloakEmail,
        bool isConfirmed,
        IPAddress? ipAddress,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        if (!isConfirmed || keycloakEmail == null)
        {
            return false;
        }

        var email = EmailAddressRules.Normalize(keycloakEmail);
        if (!EmailAddressRules.IsValid(email) || email == profile.Email)
        {
            return false;
        }

        var oldEmail = profile.Email;
        profile.ReplaceEmail(email);
        await accountRepository.PrepareOldAddressLinksRemovalAsync(profile.Id, cancellationToken);
        securityJournal.PrepareEvent(SecurityEventType.EmailChange, SecurityEventResult.Success, profile.Id, ipAddress);
        emailRequests.PrepareRequest(EmailRequest.ForEmailChangedNotice(profile.Id, oldEmail, now));

        return true;
    }
}
