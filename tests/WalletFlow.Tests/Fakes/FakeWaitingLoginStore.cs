using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Fakes;

// Remplace les connexions en attente dans les tests : les garde en mémoire, avec les mêmes règles que la vraie base, sur l'horloge
// des tests. Le vrai stockage a ses propres tests, sur la vraie base (DatabaseWaitingStoresTests).
public class FakeWaitingLoginStore : IWaitingLoginStore
{
    private readonly TimeProvider clock;
    private readonly object gate = new object();
    private readonly Dictionary<string, StoredLogin> loginsByTokenHash = new Dictionary<string, StoredLogin>();

    // Reçoit l'horloge des tests.
    public FakeWaitingLoginStore(TimeProvider clock)
    {
        this.clock = clock;
    }

    // Le nombre de connexions gardées, expirées comprises tant que le nettoyage n'est pas passé.
    public int WaitingLoginCount
    {
        get
        {
            lock (gate)
            {
                return loginsByTokenHash.Count;
            }
        }
    }

    // Garde la connexion. Comme la clé primaire de la base, une empreinte déjà prise est refusée.
    public Task SaveAsync(string tokenHash, Guid accountId, string passwordFingerprint, CancellationToken cancellationToken = default)
    {
        var expiresAt = clock.GetUtcNow() + TwoFactorAuthenticationRules.WaitingLoginLifetime;

        lock (gate)
        {
            loginsByTokenHash.Add(tokenHash, new StoredLogin(accountId, passwordFingerprint, expiresAt));
        }

        return Task.CompletedTask;
    }

    // Compte l'essai et rend la connexion, si elle n'a pas expiré et s'il lui reste des essais.
    public Task<WaitingLogin?> TryCountCodeAttemptAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();

        lock (gate)
        {
            if (!loginsByTokenHash.TryGetValue(tokenHash, out var stored)
                || stored.ExpiresAt <= now
                || stored.TriedCodeCount >= TwoFactorAuthenticationRules.MaximumCodesPerLogin)
            {
                return Task.FromResult<WaitingLogin?>(null);
            }

            stored.TriedCodeCount = stored.TriedCodeCount + 1;

            return Task.FromResult<WaitingLogin?>(new WaitingLogin
            {
                AccountId = stored.AccountId,
                PasswordFingerprint = stored.PasswordFingerprint,
                TriedCodeCount = stored.TriedCodeCount
            });
        }
    }

    // Oublie la connexion.
    public Task RemoveAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            loginsByTokenHash.Remove(tokenHash);
        }

        return Task.CompletedTask;
    }

    // Efface les connexions dont l'attente est finie.
    public Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();

        lock (gate)
        {
            var expired = loginsByTokenHash.Where(entry => entry.Value.ExpiresAt <= now).Select(entry => entry.Key).ToList();
            expired.ForEach(tokenHash => loginsByTokenHash.Remove(tokenHash));

            return Task.FromResult(expired.Count);
        }
    }

    // Une connexion gardée.
    private sealed class StoredLogin(Guid accountId, string passwordFingerprint, DateTimeOffset expiresAt)
    {
        public Guid AccountId { get; } = accountId;
        public string PasswordFingerprint { get; } = passwordFingerprint;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public int TriedCodeCount { get; set; } = 0;
    }
}
