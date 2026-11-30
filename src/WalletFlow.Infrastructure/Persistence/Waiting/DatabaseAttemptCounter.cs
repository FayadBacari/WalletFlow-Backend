using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Security;

namespace WalletFlow.Infrastructure.Persistence.Waiting;

// Compte en base les essais des limites de débit, dans une fenêtre glissante (SS §6), par la fonction fn_compter_essai : toutes
// les instances de l'API partagent les compteurs, et des essais simultanés ne dépassent jamais une limite ensemble. La clé gardée
// est l'empreinte SHA-256 du nom de la limite et de ce qu'elle compte : ni adresse IP, ni adresse e-mail en clair.
public class DatabaseAttemptCounter : IAttemptCounter
{
    // Aucune limite ne compte au-delà d'un jour : les essais plus anciens sont effacés.
    public static readonly TimeSpan KeptAttempts = TimeSpan.FromDays(1);

    private readonly WalletFlowDatabaseContext databaseContext;
    private readonly TimeProvider clock;

    // Reçoit l'accès à la base de la requête en cours et l'horloge.
    public DatabaseAttemptCounter(WalletFlowDatabaseContext databaseContext, TimeProvider clock)
    {
        this.databaseContext = databaseContext;
        this.clock = clock;
    }

    // Donne la clé gardée en base pour ce que cette limite compte : l'empreinte SHA-256 du nom de la limite et de la valeur comptée.
    public static string KeyHashOf(AttemptLimit limit, string countedKey)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(limit.Name + "\n" + countedKey)));
    }

    // Compte l'essai s'il en reste, en une seule instruction.
    public async Task<AttemptCount> TryCountAsync(AttemptLimit limit, string countedKey, CancellationToken cancellationToken = default)
    {
        var keyHash = KeyHashOf(limit, countedKey);
        var now = clock.GetUtcNow().UtcDateTime;

        var rows = await databaseContext.Database
            .SqlQuery<CountRow>(
                $"""
                SELECT accepte AS "Accepted", essai_libre AS "FreeAt"
                FROM fn_compter_essai({keyHash}::char(64), {now}::timestamptz, {limit.Window}::interval, {limit.Maximum}::integer)
                """)
            .ToListAsync(cancellationToken);

        return new AttemptCount(rows[0].Accepted, rows[0].FreeAt);
    }

    // Efface les essais de plus d'un jour.
    public async Task<int> DeleteOldAttemptsAsync(CancellationToken cancellationToken = default)
    {
        var oldestKept = clock.GetUtcNow().UtcDateTime - KeptAttempts;

        return await databaseContext.CountedAttempts.Where(row => row.CountedAt < oldestKept).ExecuteDeleteAsync(cancellationToken);
    }

    // Ce que rend fn_compter_essai.
    private sealed class CountRow
    {
        public bool Accepted { get; set; }
        public DateTime? FreeAt { get; set; }
    }
}
