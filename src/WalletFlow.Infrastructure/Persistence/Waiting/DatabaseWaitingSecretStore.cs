using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Infrastructure.Persistence.Waiting;

// Garde en base les secrets d'activation qui attendent leur premier code, 10 minutes au plus, chiffrés comme le secret d'un
// compte activé, avec l'identifiant du compte dans le calcul (SS §2 et §7). Chaque écriture est immédiate.
public class DatabaseWaitingSecretStore : IWaitingSecretStore
{
    private readonly WalletFlowDatabaseContext databaseContext;
    private readonly ITotpSecretProtector secretProtector;
    private readonly TimeProvider clock;

    // Reçoit l'accès à la base de la requête en cours, le chiffrement des secrets et l'horloge.
    public DatabaseWaitingSecretStore(WalletFlowDatabaseContext databaseContext, ITotpSecretProtector secretProtector, TimeProvider clock)
    {
        this.databaseContext = databaseContext;
        this.secretProtector = secretProtector;
        this.clock = clock;
    }

    // Chiffre le secret et le garde : un nouveau secret remplace le précédent.
    public async Task SaveAsync(Guid accountId, string secret, CancellationToken cancellationToken = default)
    {
        var encryptedSecret = secretProtector.Encrypt(secret, accountId);
        var expiresAt = clock.GetUtcNow().UtcDateTime + TwoFactorAuthenticationRules.WaitingSecretLifetime;

        await databaseContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO secret_attente (id_utilisateur, secret_chiffre_attente, date_expiration_secret)
            VALUES ({accountId}, {encryptedSecret}, {expiresAt})
            ON CONFLICT (id_utilisateur) DO UPDATE
                SET secret_chiffre_attente = EXCLUDED.secret_chiffre_attente,
                    date_expiration_secret = EXCLUDED.date_expiration_secret
            """,
            cancellationToken);
    }

    // Donne le secret déchiffré, s'il attend encore. Un secret qu'aucune clé configurée ne déchiffre, après le retrait d'une clé
    // par exemple, ne sert plus : l'activation doit recommencer.
    public async Task<string?> FindAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var encryptedSecret = await databaseContext.WaitingSecrets.AsNoTracking()
            .Where(row => row.UserId == accountId && row.ExpiresAt > now)
            .Select(row => row.EncryptedSecret)
            .SingleOrDefaultAsync(cancellationToken);

        if (encryptedSecret == null)
        {
            return null;
        }

        try
        {
            return secretProtector.Decrypt(encryptedSecret, accountId);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return null;
        }
    }

    // Oublie le secret.
    public async Task RemoveAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        await databaseContext.WaitingSecrets.Where(row => row.UserId == accountId).ExecuteDeleteAsync(cancellationToken);
    }

    // Efface les secrets dont l'attente est finie.
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        return await databaseContext.WaitingSecrets.Where(row => row.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
    }
}
