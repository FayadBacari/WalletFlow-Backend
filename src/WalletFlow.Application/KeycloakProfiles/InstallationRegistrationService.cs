using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Application.Devices;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation : l'application mobile enregistre son installation pour le compte Keycloak connecté (stratégie §5.8).
// L'installation remplace le jeton d'appareil du site : une installation inconnue envoie l'alerte « nouvel appareil », sauf la
// toute première du compte (GR Notifications). Chaque requête par jeton exige ensuite une installation enregistrée : même
// quelqu'un qui appelle l'API sans l'application, avec un mot de passe volé, doit passer par ici, et déclenche l'alerte.
public class InstallationRegistrationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IDeviceRepository deviceRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly DatabaseChangesSavingService savingService;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux comptes et aux appareils, la file d'e-mails, l'enregistrement et l'horloge.
    public InstallationRegistrationService(
        IUserAccountRepository accountRepository,
        IDeviceRepository deviceRepository,
        IEmailRequestRepository emailRequests,
        DatabaseChangesSavingService savingService,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.deviceRepository = deviceRepository;
        this.emailRequests = emailRequests;
        this.savingService = savingService;
        this.clock = clock;
    }

    // Enregistre l'installation, ou note qu'elle sert encore. Renvoie faux si le compte n'existe plus, ou si d'autres requêtes
    // l'ont changé à chaque passage.
    public async Task<bool> RegisterAsync(Guid userId, Guid installationId, CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(() => PrepareRegistrationAsync(userId, installationId, cancellationToken), false, cancellationToken);
    }

    // Un passage. Une installation connue note seulement son usage, qui la garde un an de plus. Une inconnue est ajoutée, avec
    // l'alerte si le compte a déjà un appareil ; un compte en garde 20 au plus (SS §3). Deux installations enregistrées en même
    // temps ne se croient pas toutes les deux la première : le compte, contrôlé à l'enregistrement, fait passer la seconde
    // après la première, et elle relit alors l'appareil de la première.
    private async Task<PreparedChanges<bool>> PrepareRegistrationAsync(Guid userId, Guid installationId, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);
        if (account == null)
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var fingerprint = InstallationFingerprint.Of(userId, installationId);

        if (await deviceRepository.DeviceBelongsToAccountAsync(fingerprint, userId, cancellationToken))
        {
            await deviceRepository.PrepareDeviceUseAsync(fingerprint, userId, now, cancellationToken);
            return PreparedChanges<bool>.SaveThenReturn(true);
        }

        if (await deviceRepository.HasDeviceAsync(userId, cancellationToken))
        {
            emailRequests.PrepareRequest(EmailRequest.ForNewDevice(userId, now));
        }

        await deviceRepository.PrepareOldestDevicesRemovalAsync(userId, DeviceRules.MaximumDevicesPerAccount - 1, cancellationToken);
        deviceRepository.PrepareDevice(new Device(fingerprint, userId, now));
        accountRepository.PrepareUnchangedCheck(account);

        return PreparedChanges<bool>.SaveThenReturn(true);
    }
}
