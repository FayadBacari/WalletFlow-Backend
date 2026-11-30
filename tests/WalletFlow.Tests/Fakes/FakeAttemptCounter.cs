using WalletFlow.Application.Security;

namespace WalletFlow.Tests.Fakes;

// Remplace le compteur des limites de débit dans les tests : compte en mémoire, dans la même fenêtre glissante que la vraie base
// (fn_compter_essai), sur l'horloge des tests. Garde aussi ce qui a été compté, pour que les tests le vérifient. Le vrai compteur
// a ses propres tests, sur la vraie base (DatabaseAttemptCounterTests).
public class FakeAttemptCounter : IAttemptCounter
{
    private readonly TimeProvider clock;
    private readonly object gate = new object();
    private readonly Dictionary<(string LimitName, string Key), List<DateTime>> attempts = new Dictionary<(string LimitName, string Key), List<DateTime>>();

    // Reçoit l'horloge des tests.
    public FakeAttemptCounter(TimeProvider clock)
    {
        this.clock = clock;
    }

    // Ce que chaque essai a compté, dans l'ordre, refusé ou non.
    public List<(string LimitName, string Key)> CountedAttempts { get; } = new List<(string LimitName, string Key)>();

    // Simule une limite déjà atteinte, pour chaque essai.
    public bool RefusesEveryAttempt { get; set; } = false;

    // Compte l'essai s'il reste de la place dans la fenêtre, comme la vraie base.
    public Task<AttemptCount> TryCountAsync(AttemptLimit limit, string countedKey, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        lock (gate)
        {
            CountedAttempts.Add((limit.Name, countedKey));

            if (!attempts.TryGetValue((limit.Name, countedKey), out var dates))
            {
                dates = new List<DateTime>();
                attempts[(limit.Name, countedKey)] = dates;
            }

            dates.RemoveAll(date => date <= now - limit.Window);

            if (RefusesEveryAttempt)
            {
                return Task.FromResult(new AttemptCount(false, now + limit.Window));
            }

            if (dates.Count >= limit.Maximum)
            {
                return Task.FromResult(new AttemptCount(false, dates.Min() + limit.Window));
            }

            dates.Add(now);
            return Task.FromResult(new AttemptCount(true, null));
        }
    }

    // Efface les essais de plus d'un jour.
    public Task<int> DeleteOldAttemptsAsync(CancellationToken cancellationToken = default)
    {
        var oldestKept = clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(1);

        lock (gate)
        {
            return Task.FromResult(attempts.Values.Sum(dates => dates.RemoveAll(date => date < oldestKept)));
        }
    }
}
