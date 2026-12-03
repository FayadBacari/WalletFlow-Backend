using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Devices;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Infrastructure.Persistence.Repositories;

// Lit et écrit les appareils (installations de l'application mobile) dans la base PostgreSQL.
// Les méthodes « Prepare… » n'écrivent rien : l'unité de travail enregistre tout ensemble (voir IDatabaseUnitOfWork).
public class DeviceRepository : IDeviceRepository
{
    private readonly WalletFlowDatabaseContext databaseContext;

    // Reçoit l'accès à la base de la requête en cours.
    public DeviceRepository(WalletFlowDatabaseContext databaseContext)
    {
        this.databaseContext = databaseContext;
    }

    // Prépare l'enregistrement d'un nouvel appareil du compte.
    public void PrepareDevice(Device device)
    {
        databaseContext.Devices.Add(device);
    }

    // Renvoie vrai si cette empreinte de jeton d'appareil appartient à ce compte.
    public async Task<bool> DeviceBelongsToAccountAsync(string deviceTokenHash, Guid accountId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.Devices.AnyAsync(device =>
            device.DeviceToken == deviceTokenHash
            && device.UserId == accountId,
            cancellationToken);
    }

    // Renvoie vrai si le compte a déjà au moins un appareil : sinon, c'est sa toute première connexion.
    public async Task<bool> HasDeviceAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.Devices.AnyAsync(device => device.UserId == accountId, cancellationToken);
    }

    // Prépare l'oubli des appareils les moins récemment utilisés du compte, avec les autres changements.
    public async Task PrepareOldestDevicesRemovalAsync(Guid userId, int keptCount, CancellationToken cancellationToken = default)
    {
        var oldestDevices = await databaseContext.Devices
            .Where(device => device.UserId == userId)
            .OrderByDescending(device => device.LastUsedAt)
            .ThenBy(device => device.Id)
            .Skip(keptCount)
            .ToListAsync(cancellationToken);

        databaseContext.Devices.RemoveRange(oldestDevices);
    }

    // Prépare la note d'une connexion depuis cet appareil du compte : EF Core suit l'appareil lu, et l'écrit avec la connexion.
    public async Task PrepareDeviceUseAsync(string deviceTokenHash, Guid accountId, DateTime now, CancellationToken cancellationToken = default)
    {
        var device = await databaseContext.Devices.SingleOrDefaultAsync(device =>
            device.DeviceToken == deviceTokenHash
            && device.UserId == accountId,
            cancellationToken);

        device?.RecordUse(now);
    }

    // Efface les appareils inutilisés depuis cette date. Le plus récemment utilisé de chaque compte reste : sans lui, la connexion
    // suivante passerait pour la toute première du compte, et l'alerte « nouvel appareil » ne partirait pas.
    public async Task<int> DeleteForgottenDevicesAsync(DateTime usedBefore, CancellationToken cancellationToken = default)
    {
        return await databaseContext.Devices
            .Where(device =>
                device.LastUsedAt <= usedBefore
                && databaseContext.Devices.Any(other => other.UserId == device.UserId && other.LastUsedAt > device.LastUsedAt))
            .ExecuteDeleteAsync(cancellationToken);
    }
}
