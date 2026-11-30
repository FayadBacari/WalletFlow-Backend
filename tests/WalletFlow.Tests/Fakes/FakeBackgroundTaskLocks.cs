using WalletFlow.Api.BackgroundTasks;

namespace WalletFlow.Tests.Fakes;

// Remplace les verrous des tâches de fond dans les tests : chaque verrou est libre, sauf ceux qu'un test dit tenus par une autre
// instance. Garde le nom de chaque verrou pris, et dit lesquels sont tenus en ce moment. Les vrais verrous ont leurs propres
// tests, sur la vraie base (DatabaseBackgroundTaskLocksTests).
public class FakeBackgroundTaskLocks : IBackgroundTaskLocks
{
    private readonly object gate = new object();
    private readonly HashSet<string> heldNow = new HashSet<string>();

    // Les tâches dont le verrou est tenu par une autre instance.
    public HashSet<string> HeldElsewhere { get; } = new HashSet<string>();

    // Les verrous pris, dans l'ordre.
    public List<string> TakenLocks { get; } = new List<string>();

    // Vrai si le verrou de cette tâche est tenu en ce moment par cette instance.
    public bool IsHeld(string taskName)
    {
        lock (gate)
        {
            return heldNow.Contains(taskName);
        }
    }

    // Prend le verrou, sauf s'il est tenu ailleurs ou déjà tenu ici.
    public Task<IAsyncDisposable?> TryTakeAsync(string taskName, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (HeldElsewhere.Contains(taskName) || !heldNow.Add(taskName))
            {
                return Task.FromResult<IAsyncDisposable?>(null);
            }

            TakenLocks.Add(taskName);
            return Task.FromResult<IAsyncDisposable?>(new HeldLock(this, taskName));
        }
    }

    // Un verrou pris : le libérer le rend.
    private sealed class HeldLock(FakeBackgroundTaskLocks locks, string taskName) : IAsyncDisposable
    {
        // Rend le verrou (nom imposé par .NET).
        public ValueTask DisposeAsync()
        {
            lock (locks.gate)
            {
                locks.heldNow.Remove(taskName);
            }

            return ValueTask.CompletedTask;
        }
    }
}
