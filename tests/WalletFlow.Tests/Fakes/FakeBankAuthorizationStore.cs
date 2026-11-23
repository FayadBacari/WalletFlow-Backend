using WalletFlow.Application.BankConnections;
using WalletFlow.Infrastructure.Persistence.Waiting;

namespace WalletFlow.Tests.Fakes;

// Remplace les autorisations bancaires commencées dans les tests : les garde en mémoire, avec les mêmes règles que la vraie base,
// sur l'horloge des tests. Comme la clé étrangère de la base, une connexion à renouveler doit exister et appartenir à
// l'utilisateur : les tests donnent ce contrôle. Le vrai stockage a ses propres tests, sur la vraie base (DatabaseWaitingStoresTests).
public class FakeBankAuthorizationStore : IBankAuthorizationStore
{
    private readonly TimeProvider clock;
    private readonly Func<Guid, Guid, bool> connectionBelongsToUser;
    private readonly object gate = new object();
    private readonly Dictionary<string, (PendingBankAuthorization Authorization, DateTimeOffset SavedAt)> authorizations =
        new Dictionary<string, (PendingBankAuthorization Authorization, DateTimeOffset SavedAt)>();

    // Reçoit l'horloge des tests, et ce qui dit si une connexion existe et appartient à cet utilisateur : sans lui, toute connexion
    // à renouveler est acceptée.
    public FakeBankAuthorizationStore(TimeProvider clock, Func<Guid, Guid, bool>? connectionBelongsToUser = null)
    {
        this.clock = clock;
        this.connectionBelongsToUser = connectionBelongsToUser ?? ((connectionId, userId) => true);
    }

    // Le nombre d'autorisations gardées, expirées comprises tant que le nettoyage n'est pas passé.
    public int PendingCount
    {
        get
        {
            lock (gate)
            {
                return authorizations.Count;
            }
        }
    }

    // Oublie les plus anciennes de l'utilisateur au-delà de 4, puis garde la nouvelle.
    public Task<bool> SaveAsync(string stateHash, PendingBankAuthorization authorization, CancellationToken cancellationToken = default)
    {
        if (authorization.RenewedConnectionId is Guid connectionId && !connectionBelongsToUser(connectionId, authorization.UserId))
        {
            return Task.FromResult(false);
        }

        lock (gate)
        {
            var olderStates = authorizations
                .Where(entry => entry.Value.Authorization.UserId == authorization.UserId)
                .OrderByDescending(entry => entry.Value.SavedAt)
                .Skip(DatabaseBankAuthorizationStore.MaximumPendingPerUser - 1)
                .Select(entry => entry.Key)
                .ToList();
            olderStates.ForEach(state => authorizations.Remove(state));

            authorizations.Add(stateHash, (authorization, clock.GetUtcNow()));
        }

        return Task.FromResult(true);
    }

    // Oublie le state présenté, et rend son autorisation si elle n'a pas expiré et si elle est à cet utilisateur.
    public Task<PendingBankAuthorization?> TryTakeAsync(string stateHash, Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();

        lock (gate)
        {
            if (!authorizations.Remove(stateHash, out var stored)
                || stored.Authorization.UserId != userId
                || stored.SavedAt + DatabaseBankAuthorizationStore.AuthorizationLifetime <= now)
            {
                return Task.FromResult<PendingBankAuthorization?>(null);
            }

            return Task.FromResult<PendingBankAuthorization?>(stored.Authorization);
        }
    }

    // Efface les autorisations dont l'attente est finie.
    public Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();

        lock (gate)
        {
            var expired = authorizations
                .Where(entry => entry.Value.SavedAt + DatabaseBankAuthorizationStore.AuthorizationLifetime <= now)
                .Select(entry => entry.Key)
                .ToList();
            expired.ForEach(state => authorizations.Remove(state));

            return Task.FromResult(expired.Count);
        }
    }
}
