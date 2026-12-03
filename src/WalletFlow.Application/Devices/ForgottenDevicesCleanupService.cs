using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Devices;

// Cas d'utilisation : oublie les appareils inutilisés depuis un an, sauf le plus récent de chaque compte (SS §3). Une
// installation oubliée doit se réenregistrer, et envoie alors l'alerte « nouvel appareil ».
public class ForgottenDevicesCleanupService
{
    private readonly IDeviceRepository deviceRepository;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux appareils et l'horloge.
    public ForgottenDevicesCleanupService(IDeviceRepository deviceRepository, TimeProvider clock)
    {
        this.deviceRepository = deviceRepository;
        this.clock = clock;
    }

    // Oublie les appareils inutilisés depuis un an, et renvoie leur nombre.
    public async Task<int> DeleteForgottenDevicesAsync(CancellationToken cancellationToken = default)
    {
        return await deviceRepository.DeleteForgottenDevicesAsync(clock.GetUtcNow().UtcDateTime - DeviceRules.Lifetime, cancellationToken);
    }
}
