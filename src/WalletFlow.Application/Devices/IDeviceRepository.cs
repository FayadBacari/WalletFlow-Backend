using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Devices;

// Accès à la base pour les appareils, c'est-à-dire les installations de l'application mobile (stratégie §5.8). Implémenté dans
// la couche Infrastructure. Les méthodes « Prepare… » n'écrivent rien : voir IDatabaseUnitOfWork. Les autres agissent tout de suite.
public interface IDeviceRepository
{
    // Prépare l'enregistrement d'un nouvel appareil du compte.
    void PrepareDevice(Device device);

    // Renvoie vrai si cette empreinte d'installation appartient à ce compte.
    Task<bool> DeviceBelongsToAccountAsync(string deviceTokenHash, Guid accountId, CancellationToken cancellationToken = default);

    // Renvoie vrai si le compte a déjà au moins un appareil : sinon, c'est sa toute première installation.
    Task<bool> HasDeviceAsync(Guid accountId, CancellationToken cancellationToken = default);

    // Prépare l'oubli des appareils les moins récemment utilisés du compte, pour n'en garder que ce nombre.
    Task PrepareOldestDevicesRemovalAsync(Guid userId, int keptCount, CancellationToken cancellationToken = default);

    // Prépare la note d'un usage de cet appareil du compte.
    Task PrepareDeviceUseAsync(string deviceTokenHash, Guid accountId, DateTime now, CancellationToken cancellationToken = default);

    // Efface les appareils inutilisés depuis cette date, sauf le plus récemment utilisé de chaque compte, et renvoie leur nombre.
    Task<int> DeleteForgottenDevicesAsync(DateTime usedBefore, CancellationToken cancellationToken = default);
}
