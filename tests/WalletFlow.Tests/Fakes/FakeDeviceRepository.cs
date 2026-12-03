using WalletFlow.Application.Devices;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Fakes;

// Remplace la vraie base dans les tests : garde les appareils (installations de l'application) en mémoire. Les appareils
// préparés ne sont gardés qu'avec les autres changements (voir FakeDatabaseUnitOfWork). Chaque vue (voir CreateView) a ses
// propres changements en attente, comme un DbContext, sur la même fausse base.
public class FakeDeviceRepository : IDeviceRepository, ITransactionalFakeRepository
{
    private readonly Store store;
    private readonly object pendingChangesLock;
    private readonly List<Device> preparedDevices = new List<Device>();
    private readonly List<Device> preparedDeviceRemovals = new List<Device>();
    private readonly List<(Device Device, DateTime UsedAt)> preparedDeviceUses = new List<(Device Device, DateTime UsedAt)>();

    // La fausse base, commune à toutes les vues.
    public FakeDeviceRepository()
        : this(new Store())
    {
    }

    // Crée une vue sur cette fausse base.
    private FakeDeviceRepository(Store store)
    {
        this.store = store;
        pendingChangesLock = store.Gate;
    }

    // Ce que la fausse base contient, et les dates des passages de l'oubli des appareils.
    public List<Device> SavedDevices => store.SavedDevices;
    public List<DateTime> DeviceCleanupDates => store.DeviceCleanupDates;

    // Crée une autre vue sur la même fausse base, avec ses propres changements en attente.
    public FakeDeviceRepository CreateView()
    {
        return new FakeDeviceRepository(store);
    }

    // Garde l'appareil de côté : il ne sera gardé qu'avec les autres changements.
    public void PrepareDevice(Device device)
    {
        lock (pendingChangesLock)
        {
            preparedDevices.Add(device);
        }
    }

    // Cherche en mémoire cette empreinte d'installation, pour ce compte.
    public Task<bool> DeviceBelongsToAccountAsync(string deviceTokenHash, Guid accountId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            return Task.FromResult(SavedDevices.Any(device => device.DeviceToken == deviceTokenHash && device.UserId == accountId));
        }
    }

    // Cherche en mémoire un appareil de ce compte.
    public Task<bool> HasDeviceAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            return Task.FromResult(SavedDevices.Any(device => device.UserId == accountId));
        }
    }

    // Garde de côté l'oubli des appareils les moins récemment utilisés du compte, au-delà de ce nombre.
    public Task PrepareOldestDevicesRemovalAsync(Guid userId, int keptCount, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            preparedDeviceRemovals.AddRange(SavedDevices
                .Where(device => device.UserId == userId)
                .OrderByDescending(device => device.LastUsedAt)
                .ThenBy(device => device.Id)
                .Skip(keptCount));
        }

        return Task.CompletedTask;
    }

    // Garde de côté l'usage de cet appareil du compte : il ne sera noté qu'avec les autres changements.
    public Task PrepareDeviceUseAsync(string deviceTokenHash, Guid accountId, DateTime now, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var device = SavedDevices.SingleOrDefault(saved => saved.DeviceToken == deviceTokenHash && saved.UserId == accountId);
            if (device != null)
            {
                preparedDeviceUses.Add((device, now));
            }
        }

        return Task.CompletedTask;
    }

    // Garde la date du passage. La vraie règle d'effacement est testée sur la vraie base.
    public Task<int> DeleteForgottenDevicesAsync(DateTime usedBefore, CancellationToken cancellationToken = default)
    {
        DeviceCleanupDates.Add(usedBefore);
        return Task.FromResult(0);
    }

    // Aucune panne simulée pour les appareils.
    public void ThrowIfTableIsDown()
    {
    }

    // Aucune autre requête simulée ne change les appareils.
    public bool HasConcurrentChange()
    {
        return false;
    }

    // Oublie les appareils et les oublis préparés.
    public void Rollback()
    {
        lock (pendingChangesLock)
        {
            preparedDevices.Clear();
            preparedDeviceRemovals.Clear();
            preparedDeviceUses.Clear();
        }
    }

    // L'autre requête simulée a changé le compte, pas les appareils : il n'y a rien à écrire ici.
    public void ApplyConcurrentChanges()
    {
    }

    // Oublie les appareils retirés, note les usages, puis garde les appareils préparés.
    public void Commit()
    {
        lock (pendingChangesLock)
        {
            SavedDevices.RemoveAll(preparedDeviceRemovals.Contains);
            foreach (var (device, usedAt) in preparedDeviceUses)
            {
                device.RecordUse(usedAt);
            }

            SavedDevices.AddRange(preparedDevices);
            Rollback();
        }
    }

    // La fausse base, commune à toutes les vues.
    private sealed class Store
    {
        public object Gate { get; } = new object();
        public List<Device> SavedDevices { get; } = new List<Device>();
        public List<DateTime> DeviceCleanupDates { get; } = new List<DateTime>();
    }
}
