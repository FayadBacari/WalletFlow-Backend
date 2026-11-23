using WalletFlow.Domain.BagsAndSuggestions;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Bags;

// Accès aux sacs des utilisateurs et à leurs mouvements. Implémenté dans la couche Infrastructure.
// Chaque recherche reçoit l'utilisateur de la session : le sac d'un autre n'est jamais trouvé (SS §4).
// Les objets lus sont suivis, et les méthodes « Prepare… » n'écrivent rien (voir IDatabaseUnitOfWork).
public interface IBagRepository
{
    // Donne tous les sacs de l'utilisateur, dans aucun ordre particulier.
    Task<List<Bag>> FindAllAsync(Guid userId, CancellationToken cancellationToken = default);

    // Cherche ce sac parmi ceux de l'utilisateur. Renvoie null s'il n'existe pas, ou s'il est à un autre.
    Task<Bag?> FindAsync(Guid userId, Guid bagId, CancellationToken cancellationToken = default);

    // Compte les sacs de l'utilisateur.
    Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default);

    // Donne le solde de chaque sac de l'utilisateur (DD §11) : les mouvements arrivés dans le sac moins ceux qui en sont partis.
    // Chaque sac de l'utilisateur y est, avec 0 s'il n'a aucun mouvement. Le sac d'un autre n'y est jamais.
    Task<Dictionary<Guid, long>> SumBalancesAsync(Guid userId, CancellationToken cancellationToken = default);

    // Compte les mouvements des sacs de l'utilisateur faits depuis cette date.
    Task<int> CountMovementsSinceAsync(Guid userId, DateTime since, CancellationToken cancellationToken = default);

    // Donne une page de l'historique de ce sac de l'utilisateur, les mouvements les plus récents d'abord,
    // et le nombre de tous ses mouvements. La page est vide si le sac n'est pas à lui.
    Task<BagHistoryPage> FindHistoryAsync(Guid userId, Guid bagId, int page, int pageSize, CancellationToken cancellationToken = default);

    // Lit le verrou des sacs de l'utilisateur. Il doit être lu avant tout ce que les contrôles lisent (voir PrepareBagsLockCheck).
    // Renvoie faux si son compte n'existe plus.
    Task<bool> ReadBagsLockAsync(Guid userId, CancellationToken cancellationToken = default);

    // Le verrou des sacs lu sera écrit avec les changements : l'enregistrement échoue alors si une autre écriture des sacs de cet
    // utilisateur est passée depuis sa lecture. Les créations de sacs, les déplacements d'argent et les calculs des suggestions
    // d'un même utilisateur passent ainsi un par un : deux requêtes ne peuvent pas passer ensemble le contrôle du nombre de sacs ou
    // celui des montants (SS §5). Les autres écritures de l'utilisateur, comme une connexion, ne les gênent pas.
    void PrepareBagsLockCheck(Guid userId);

    // Lit la ligne de l'utilisateur et la suit, pour le calcul des suggestions qui y note son mois : changée, elle est écrite avec
    // le contrôle de sa version. Renvoie null si son compte n'existe plus.
    Task<User?> FindUserAsync(Guid userId, CancellationToken cancellationToken = default);

    // Garde de côté un nouveau sac : il ne sera enregistré qu'avec les autres changements.
    void PrepareBag(Bag bag);

    // Garde de côté un nouveau mouvement : il ne sera enregistré qu'avec les autres changements.
    void PrepareMovement(BagMovement movement);

    // Prépare la suppression de ce sac, lu par FindAsync. À l'enregistrement, la base remet son argent dans l'argent disponible :
    // ses mouvements avec l'argent disponible disparaissent, et ceux avec un autre sac gardent l'autre sac (MPD).
    void PrepareDeletion(Bag bag);
}
