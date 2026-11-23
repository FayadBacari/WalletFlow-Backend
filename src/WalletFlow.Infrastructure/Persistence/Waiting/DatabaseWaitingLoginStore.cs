using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Infrastructure.Persistence.Waiting;

// Garde en base les connexions qui attendent leur code, 5 minutes au plus (SS §2) : toutes les instances de l'API les voient, et
// un redémarrage ne les perd pas. Chaque écriture est immédiate, et le compte des codes se fait en une seule instruction.
public class DatabaseWaitingLoginStore : IWaitingLoginStore
{
    private readonly WalletFlowDatabaseContext databaseContext;
    private readonly TimeProvider clock;

    // Reçoit l'accès à la base de la requête en cours et l'horloge qui mesure l'attente.
    public DatabaseWaitingLoginStore(WalletFlowDatabaseContext databaseContext, TimeProvider clock)
    {
        this.databaseContext = databaseContext;
        this.clock = clock;
    }

    // Garde la nouvelle connexion, avec sa date de fin.
    public async Task SaveAsync(string tokenHash, Guid accountId, string passwordFingerprint, CancellationToken cancellationToken = default)
    {
        var expiresAt = clock.GetUtcNow().UtcDateTime + TwoFactorAuthenticationRules.WaitingLoginLifetime;

        await databaseContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO connexion_attente (empreinte_jeton_attente, empreinte_mdp_verifie, date_expiration_attente, id_utilisateur)
            VALUES ({tokenHash}, {passwordFingerprint}, {expiresAt}, {accountId})
            """,
            cancellationToken);
    }

    // Compte l'essai et rend la connexion dans la même instruction : deux requêtes simultanées reçoivent chacune leur numéro.
    public async Task<WaitingLogin?> TryCountCodeAttemptAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        var rows = await databaseContext.Database
            .SqlQuery<CountedWaitingLogin>(
                $"""
                UPDATE connexion_attente SET nb_codes_essayes = nb_codes_essayes + 1
                WHERE empreinte_jeton_attente = {tokenHash}
                  AND date_expiration_attente > {now}
                  AND nb_codes_essayes < {TwoFactorAuthenticationRules.MaximumCodesPerLogin}
                RETURNING id_utilisateur AS "AccountId", empreinte_mdp_verifie AS "PasswordFingerprint",
                          nb_codes_essayes AS "TriedCodeCount"
                """)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return null;
        }

        return new WaitingLogin
        {
            AccountId = rows[0].AccountId,
            PasswordFingerprint = rows[0].PasswordFingerprint,
            TriedCodeCount = rows[0].TriedCodeCount
        };
    }

    // Oublie la connexion.
    public async Task RemoveAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        await databaseContext.WaitingLogins.Where(row => row.TokenHash == tokenHash).ExecuteDeleteAsync(cancellationToken);
    }

    // Efface les connexions dont l'attente est finie.
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        return await databaseContext.WaitingLogins.Where(row => row.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
    }

    // Ce que rend le compte d'un essai.
    private sealed class CountedWaitingLogin
    {
        public Guid AccountId { get; set; }
        public string PasswordFingerprint { get; set; } = string.Empty;
        public short TriedCodeCount { get; set; }
    }
}
