using System.Net;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Application.Devices;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation : relie un jeton de Keycloak, déjà vérifié, au profil WalletFlow de la personne, à chaque requête (SS §3 et
// §4). Le profil se retrouve par l'identifiant du compte Keycloak (sub), jamais par l'adresse : elle peut changer chez Keycloak.
// Pendant les 30 jours d'une demande de suppression, seul un jeton né d'une connexion plus récente que la demande sert, et il
// annule la demande, comme une connexion par l'API (GR Suppression). Passé ces 30 jours, aucun jeton ne sert plus : l'effacement
// commence par le compte Keycloak, et un jeton né juste avant ne doit pas sauver le profil qui reste encore en base.
// Chaque requête recopie aussi l'adresse du jeton si elle a changé chez Keycloak (D9), et dit si l'installation de l'application
// qui l'envoie est connue du compte : l'alerte « nouvel appareil » en dépend (GR Notifications).
public class KeycloakTokenAccessService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IDeviceRepository deviceRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly IEmailRequestRepository emailRequests;
    private readonly KeycloakEmailCopy emailCopy;
    private readonly SecurityJournalService securityJournal;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la vérification a besoin.
    public KeycloakTokenAccessService(
        IUserAccountRepository accountRepository,
        IDeviceRepository deviceRepository,
        DatabaseChangesSavingService savingService,
        IEmailRequestRepository emailRequests,
        KeycloakEmailCopy emailCopy,
        SecurityJournalService securityJournal,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.deviceRepository = deviceRepository;
        this.savingService = savingService;
        this.emailRequests = emailRequests;
        this.emailCopy = emailCopy;
        this.securityJournal = securityJournal;
        this.clock = clock;
    }

    // Cherche le profil du compte Keycloak du jeton, et dit ce que le jeton permet. ipAddress va au journal si l'adresse change.
    public async Task<KeycloakTokenAccess> CheckAsync(KeycloakTokenFacts token, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(
            () => PrepareAccessAsync(token, ipAddress, cancellationToken),
            new KeycloakTokenAccess.ReauthenticationRequired(),
            cancellationToken);
    }

    // Un passage : lit le profil, annule sa demande de suppression si la connexion du jeton est plus récente, recopie son adresse
    // si elle a changé, puis cherche l'installation. Deux requêtes simultanées n'annulent la demande et ne recopient l'adresse
    // qu'une fois : le profil est contrôlé à l'enregistrement, et la seconde relit un profil déjà à jour, sans nouvel e-mail.
    private async Task<PreparedChanges<KeycloakTokenAccess>> PrepareAccessAsync(
        KeycloakTokenFacts token,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var profile = await accountRepository.FindByKeycloakSubjectAsync(token.Subject, cancellationToken);

        if (profile == null)
        {
            return PreparedChanges<KeycloakTokenAccess>.NothingToSave(new KeycloakTokenAccess.NoProfile());
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var hasCancelledDeletion = false;

        if (profile.DeletionRequestedAt != null)
        {
            // Les 30 jours sont passés : le compte est peut-être déjà effacé chez Keycloak, et la tâche horaire efface bientôt la
            // base. Annuler maintenant laisserait un profil sans compte Keycloak.
            if (profile.IsDueForErasureAt(now))
            {
                return PreparedChanges<KeycloakTokenAccess>.NothingToSave(new KeycloakTokenAccess.ErasureDue());
            }

            // La connexion du jeton date d'avant la demande, ou de la même seconde : le jeton ne sert plus (auth_time est en
            // secondes).
            if (token.AuthenticatedAt <= profile.DeletionRequestedAt.Value)
            {
                return PreparedChanges<KeycloakTokenAccess>.NothingToSave(new KeycloakTokenAccess.ReauthenticationRequired());
            }

            profile.CancelDeletion();
            emailRequests.PrepareRequest(EmailRequest.ForDeletionCancellation(profile.Id, now));
            securityJournal.PrepareEvent(SecurityEventType.DeletionCancellation, SecurityEventResult.Success, profile.Id, ipAddress);
            hasCancelledDeletion = true;
        }

        var hasNewEmail = await emailCopy.PrepareUpdateAsync(profile, token.Email, token.IsEmailConfirmed, ipAddress, now, cancellationToken);
        var isInstallationKnown = token.InstallationId is Guid installationId
            && await deviceRepository.DeviceBelongsToAccountAsync(InstallationFingerprint.Of(profile.Id, installationId), profile.Id, cancellationToken);

        var access = new KeycloakTokenAccess.Granted
        {
            UserId = profile.Id,
            HasCancelledDeletion = hasCancelledDeletion,
            IsInstallationKnown = isInstallationKnown
        };

        return hasCancelledDeletion || hasNewEmail
            ? PreparedChanges<KeycloakTokenAccess>.SaveThenReturn(access)
            : PreparedChanges<KeycloakTokenAccess>.NothingToSave(access);
    }
}
