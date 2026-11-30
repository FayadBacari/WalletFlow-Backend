using Microsoft.EntityFrameworkCore;
using WalletFlow.Infrastructure.Persistence.Rows;

namespace WalletFlow.Infrastructure.Persistence;

// Le contrôle du verrou d'un domaine d'un utilisateur (table verrou_utilisateur), pour un dépôt : le verrou est lu avant les
// contrôles, puis écrit avec les changements, en vérifiant sa version (xmin). Si une autre écriture du même domaine est passée
// entre-temps, l'enregistrement échoue et le passage suivant refait les contrôles. Seules les écritures de ce domaine se gênent :
// une connexion ou un changement de réglage, qui écrivent la ligne de l'utilisateur, ne font plus échouer une réponse à une stratégie.
//
// Le premier usage crée le verrou : deux premiers usages simultanés butent sur sa clé primaire, et un compte effacé entre-temps
// sur sa clé étrangère. Ces deux refus sont des conflits (voir PostgresErrors.IsConflict) : le passage suivant relit tout.
public sealed class UserLockCheck
{
    private readonly WalletFlowDatabaseContext databaseContext;
    private readonly string domain;
    private UserLockRow? readLock = null;
    private bool isNew = false;

    // Reçoit l'accès à la base de la requête en cours et le domaine du verrou.
    public UserLockCheck(WalletFlowDatabaseContext databaseContext, string domain)
    {
        this.databaseContext = databaseContext;
        this.domain = domain;
    }

    // Lit le verrou de cet utilisateur et le suit. Renvoie faux si son compte n'existe plus.
    public async Task<bool> ReadAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        readLock = null;

        if (!await databaseContext.Users.AnyAsync(user => user.Id == userId, cancellationToken))
        {
            return false;
        }

        var existingLock = await databaseContext.UserLocks
            .SingleOrDefaultAsync(row => row.UserId == userId && row.Domain == domain, cancellationToken);
        isNew = existingLock == null;
        readLock = existingLock ?? new UserLockRow { UserId = userId, Domain = domain };

        return true;
    }

    // Prépare l'écriture du verrou lu : créé s'il n'existait pas, sinon avec une version de plus. Il doit avoir été lu, pour cet
    // utilisateur, dans ce passage.
    public void Prepare(Guid userId)
    {
        if (readLock == null || readLock.UserId != userId)
        {
            throw new InvalidOperationException("Le verrou de l'utilisateur doit être lu avant les contrôles qu'il protège.");
        }

        if (isNew)
        {
            databaseContext.UserLocks.Add(readLock);
            isNew = false;
            return;
        }

        readLock.Version = readLock.Version + 1;
    }
}
