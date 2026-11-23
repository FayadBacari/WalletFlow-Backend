using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Persistence;

namespace WalletFlow.Infrastructure.Persistence;

// L'unité de travail de la requête en cours, avec EF Core. EF Core suit les objets lus par les dépôts :
// SaveChangesAsync enregistre ce que leurs règles ont changé et ce que les dépôts ont préparé, en une seule transaction SQL, ou rien.
public class EntityFrameworkDatabaseUnitOfWork : IDatabaseUnitOfWork
{
    private readonly WalletFlowDatabaseContext databaseContext;

    // Reçoit l'accès à la base de la requête en cours, le même que celui des dépôts.
    public EntityFrameworkDatabaseUnitOfWork(WalletFlowDatabaseContext databaseContext)
    {
        this.databaseContext = databaseContext;
    }

    // Enregistre tout. La version de chaque ligne (xmin, voir RowVersionConfiguration) fait échouer l'écriture si une autre requête
    // a changé ou effacé la ligne depuis sa lecture : EF Core annule alors toute la transaction,
    // et les objets sont oubliés pour pouvoir tout relire.
    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await databaseContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            databaseContext.ChangeTracker.Clear();
            return false;
        }
        catch (Exception exception) when (PostgresErrors.IsConflict(exception))
        {
            // Une autre requête vient d'écrire au même instant (voir PostgresErrors.IsConflict) : c'est aussi un conflit.
            // L'erreur arrive sous plusieurs formes selon le moment où PostgreSQL la voit : elle est cherchée dans toute la chaîne.
            // Tout est oublié, et le passage suivant relit tout. Toute autre erreur reste une panne.
            databaseContext.ChangeTracker.Clear();
            return false;
        }
        catch (Exception)
        {
            // Une panne, comme une base qui ne répond plus ou un enregistrement annulé : rien n'est écrit, et les changements en
            // attente sont oubliés aussi. Un appelant qui rattrape la panne et réutilise cet accès à la base n'enverra donc jamais
            // ces changements avec les siens.
            databaseContext.ChangeTracker.Clear();
            throw;
        }
    }
}
