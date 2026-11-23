using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.BankConnections;

namespace WalletFlow.Infrastructure.Persistence.Waiting;

// Garde en base les autorisations bancaires commencées, 15 minutes au plus, 5 au plus par utilisateur (SS §7) : le retour de la
// banque peut arriver sur une autre instance de l'API. Chaque écriture est immédiate.
public class DatabaseBankAuthorizationStore : IBankAuthorizationStore
{
    public static readonly TimeSpan AuthorizationLifetime = TimeSpan.FromMinutes(15);
    public const int MaximumPendingPerUser = 5;

    private readonly WalletFlowDatabaseContext databaseContext;
    private readonly TimeProvider clock;

    // Reçoit l'accès à la base de la requête en cours et l'horloge qui mesure l'attente.
    public DatabaseBankAuthorizationStore(WalletFlowDatabaseContext databaseContext, TimeProvider clock)
    {
        this.databaseContext = databaseContext;
        this.clock = clock;
    }

    // Oublie les plus anciennes autorisations de l'utilisateur au-delà de 4 et garde la nouvelle, dans une seule instruction : tout
    // passe, ou rien. La base refuse une connexion à renouveler qui n'existe plus ou qui est à un autre utilisateur
    // (fk_autorisation_connexion) : rien n'est alors gardé, ni oublié.
    public async Task<bool> SaveAsync(string stateHash, PendingBankAuthorization authorization, CancellationToken cancellationToken = default)
    {
        databaseContext.ThrowIfChangesArePending();
        var now = clock.GetUtcNow().UtcDateTime;
        var expiresAt = now + AuthorizationLifetime;

        try
        {
            await databaseContext.Database.ExecuteSqlAsync(
                $"""
                WITH oubliees AS (
                    DELETE FROM autorisation_attente
                    WHERE empreinte_state IN (
                        SELECT empreinte_state FROM autorisation_attente
                        WHERE id_utilisateur = {authorization.UserId}
                        ORDER BY date_debut_attente DESC
                        OFFSET {MaximumPendingPerUser - 1}))
                INSERT INTO autorisation_attente (empreinte_state, nom_banque_attente, date_debut_attente, date_expiration_state,
                                                  id_connexion_renouvelee, id_utilisateur)
                VALUES ({stateHash}, {authorization.BankName}, {now}, {expiresAt}, {authorization.RenewedConnectionId}, {authorization.UserId})
                """,
                cancellationToken);
            return true;
        }
        catch (Exception exception) when (PostgresErrors.IsForeignKeyViolation(exception, PostgresErrors.AuthorizationConnectionForeignKey))
        {
            return false;
        }
    }

    // Reprend l'autorisation en l'effaçant, dans la même instruction : elle ne sert qu'une fois, même sur deux instances. Le state
    // présenté est effacé même s'il a expiré ou s'il est à un autre utilisateur : un lien piégé, avec le state de son auteur, ne
    // peut plus servir à cet auteur une fois ouvert par sa victime.
    public async Task<PendingBankAuthorization?> TryTakeAsync(string stateHash, Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        var rows = await databaseContext.Database
            .SqlQuery<TakenAuthorization>(
                $"""
                DELETE FROM autorisation_attente
                WHERE empreinte_state = {stateHash}
                RETURNING id_utilisateur AS "UserId", nom_banque_attente AS "BankName",
                          id_connexion_renouvelee AS "RenewedConnectionId", date_expiration_state AS "ExpiresAt"
                """)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0 || rows[0].UserId != userId || rows[0].ExpiresAt <= now)
        {
            return null;
        }

        return new PendingBankAuthorization(userId, rows[0].BankName, rows[0].RenewedConnectionId);
    }

    // Efface les autorisations dont l'attente est finie.
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        return await databaseContext.PendingBankAuthorizations.Where(row => row.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
    }

    // Ce que rend la reprise d'une autorisation.
    private sealed class TakenAuthorization
    {
        public Guid UserId { get; set; }
        public string BankName { get; set; } = string.Empty;
        public Guid? RenewedConnectionId { get; set; }
        public DateTime ExpiresAt { get; set; }
    }
}
