using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Fakes;

// Remplace les secrets en attente dans les tests : les garde en mémoire, sans les chiffrer, avec la même durée que la vraie base,
// sur l'horloge des tests. Le vrai stockage, chiffré, a ses propres tests, sur la vraie base (DatabaseWaitingStoresTests).
public class FakeWaitingSecretStore : IWaitingSecretStore
{
    private readonly TimeProvider clock;
    private readonly object gate = new object();
    private readonly Dictionary<Guid, (string Secret, DateTimeOffset ExpiresAt)> secretsByAccountId = new Dictionary<Guid, (string Secret, DateTimeOffset ExpiresAt)>();

    // Reçoit l'horloge des tests.
    public FakeWaitingSecretStore(TimeProvider clock)
    {
        this.clock = clock;
    }

    // Le nombre de secrets gardés, expirés compris tant que le nettoyage n'est pas passé.
    public int WaitingSecretCount
    {
        get
        {
            lock (gate)
            {
                return secretsByAccountId.Count;
            }
        }
    }

    // Garde le secret : un nouveau remplace le précédent.
    public Task SaveAsync(Guid accountId, string secret, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            secretsByAccountId[accountId] = (secret, clock.GetUtcNow() + TwoFactorAuthenticationRules.WaitingSecretLifetime);
        }

        return Task.CompletedTask;
    }

    // Donne le secret s'il n'a pas expiré.
    public Task<string?> FindAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();

        lock (gate)
        {
            return Task.FromResult(
                secretsByAccountId.TryGetValue(accountId, out var stored) && stored.ExpiresAt > now ? stored.Secret : null);
        }
    }

    // Oublie le secret.
    public Task RemoveAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            secretsByAccountId.Remove(accountId);
        }

        return Task.CompletedTask;
    }

    // Efface les secrets dont l'attente est finie.
    public Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();

        lock (gate)
        {
            var expired = secretsByAccountId.Where(entry => entry.Value.ExpiresAt <= now).Select(entry => entry.Key).ToList();
            expired.ForEach(accountId => secretsByAccountId.Remove(accountId));

            return Task.FromResult(expired.Count);
        }
    }
}
