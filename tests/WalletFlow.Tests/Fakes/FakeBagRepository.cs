using WalletFlow.Application.Bags;
using WalletFlow.Domain.BagsAndSuggestions;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Fakes;

// Remplace la vraie base dans les tests : garde les sacs et leurs mouvements en mémoire. Ce qui est préparé n'est gardé
// qu'avec les autres changements (voir FakeDatabaseUnitOfWork). La suppression d'un sac suit les règles de la vraie base :
// ses mouvements avec l'argent disponible disparaissent, et ceux avec un autre sac gardent l'autre sac.
// Les requêtes SQL elles-mêmes sont testées sur la vraie base (BagRepositoryTests). Chaque vue (voir CreateView) a ses propres changements en attente, comme un DbContext, sur la même fausse base.
public class FakeBagRepository : IBagRepository, ITransactionalFakeRepository
{
    private readonly Store store;
    private readonly object pendingChangesLock;

    // La fausse base, commune à toutes les vues : ce qui est enregistré, la version de la ligne de l'utilisateur, ce que les tests vérifient, et les autres requêtes simulées.
    private sealed class Store
    {
        public object Gate { get; } = new object();

        public List<User> SavedUsers { get; set; } = new List<User>();

        public List<Bag> SavedBags { get; set; } = new List<Bag>();

        public List<BagMovement> SavedMovements { get; set; } = new List<BagMovement>();

        public List<Guid> CommittedLockChecks { get; set; } = new List<Guid>();

        public BagMovement? MovementSavedBeforeSave { get; set; } = null;

        public Bag? BagCreatedBeforeSave { get; set; } = null;

        public Guid? BagDeletedBeforeSave { get; set; } = null;

        public int Conflicts { get; set; } = 0;

        public BagMovement? MovementSavedAfterBalancesRead { get; set; } = null;

        public Bag? BagCreatedAfterCount { get; set; } = null;

        public int BagsLockVersion { get; set; } = 0;
    }

    private readonly List<Bag> preparedBags = new List<Bag>();
    private readonly List<BagMovement> preparedMovements = new List<BagMovement>();
    private readonly List<Bag> preparedDeletions = new List<Bag>();
    private readonly List<Guid> checkedLocks = new List<Guid>();
    private readonly ReadCopies<Bag> readBags = new ReadCopies<Bag>();
    private readonly ReadCopies<User> readUsers = new ReadCopies<User>();
    private Action? concurrentChanges = null;

    // La version du verrou des sacs lue par cette vue. Celle de la base (Store.BagsLockVersion), comme xmin dans la vraie base,
    // change quand une autre requête simulée enregistre un mouvement ou un sac. Le contrôle du verrou échoue s'il a changé depuis
    // sa lecture.
    private int? lockVersionAtRead = null;

    // Ce que la fausse base contient. La liste des comptes peut être celle du faux dépôt des comptes, où l'inscription écrit.
    public List<User> SavedUsers => store.SavedUsers;
    public List<Bag> SavedBags => store.SavedBags;
    public List<BagMovement> SavedMovements => store.SavedMovements;

    // Ce que les tests vérifient : les utilisateurs dont le verrou des sacs a été écrit par un enregistrement réussi.
    public List<Guid> CommittedLockChecks => store.CommittedLockChecks;

    // Simule une autre requête qui enregistre ce mouvement juste avant l'enregistrement d'un déplacement ou d'une création :
    // elle a réécrit la ligne de l'utilisateur, dont la version a changé.
    public BagMovement? MovementSavedBeforeSave
    {
        get => store.MovementSavedBeforeSave;
        set => store.MovementSavedBeforeSave = value;
    }

    // Simule une autre requête qui crée ce sac juste avant l'enregistrement d'un déplacement ou d'une création.
    public Bag? BagCreatedBeforeSave
    {
        get => store.BagCreatedBeforeSave;
        set => store.BagCreatedBeforeSave = value;
    }

    // Simule une autre requête qui supprime ce sac juste avant le prochain enregistrement qui écrit quelque chose.
    public Guid? BagDeletedBeforeSave
    {
        get => store.BagDeletedBeforeSave;
        set => store.BagDeletedBeforeSave = value;
    }

    // Simule d'autres requêtes qui écrivent les mêmes lignes juste avant chaque enregistrement : un conflit chacune.
    public int Conflicts
    {
        get => store.Conflicts;
        set => store.Conflicts = value;
    }

    // Simule une autre requête qui enregistre ce mouvement juste après la lecture des soldes : les soldes lus sont déjà anciens,
    // et la ligne de l'utilisateur change de version.
    public BagMovement? MovementSavedAfterBalancesRead
    {
        get => store.MovementSavedAfterBalancesRead;
        set => store.MovementSavedAfterBalancesRead = value;
    }

    // Simule une autre requête qui crée ce sac juste après le compte des sacs : le nombre lu est déjà ancien,
    // et la ligne de l'utilisateur change de version.
    public Bag? BagCreatedAfterCount
    {
        get => store.BagCreatedAfterCount;
        set => store.BagCreatedAfterCount = value;
    }

    // Crée une fausse base sans compte, et sa première vue.
    public FakeBagRepository()
        : this(new Store())
    {
    }

    // Crée une fausse base qui partage cette liste de comptes, par exemple avec le faux dépôt des comptes, et sa première vue.
    public FakeBagRepository(List<User> savedUsers)
        : this(new Store { SavedUsers = savedUsers })
    {
    }

    // Crée une vue sur cette fausse base.
    private FakeBagRepository(Store store)
    {
        this.store = store;
        pendingChangesLock = store.Gate;
    }

    // Crée une autre vue sur la même fausse base, avec ses propres changements en attente.
    public FakeBagRepository CreateView()
    {
        return new FakeBagRepository(store);
    }

    // Donne les sacs gardés pour cet utilisateur.
    public Task<List<Bag>> FindAllAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var bags = SavedBags.Where(bag => bag.UserId == userId).ToList();

            foreach (var bag in bags)
            {
                readBags.Keep(bag);
            }

            return Task.FromResult(bags);
        }
    }

    // Cherche le sac parmi ceux de l'utilisateur.
    public Task<Bag?> FindAsync(Guid userId, Guid bagId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var bag = SavedBags.SingleOrDefault(saved => saved.Id == bagId && saved.UserId == userId);

            if (bag != null)
            {
                readBags.Keep(bag);
            }

            return Task.FromResult(bag);
        }
    }

    // Compte les sacs gardés pour cet utilisateur, puis laisse passer l'autre requête simulée s'il y en a une.
    public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var count = SavedBags.Count(bag => bag.UserId == userId);

            var createdBag = BagCreatedAfterCount;
            if (createdBag != null)
            {
                BagCreatedAfterCount = null;
                SavedBags.Add(createdBag);
                store.BagsLockVersion = store.BagsLockVersion + 1;
            }

            return Task.FromResult(count);
        }
    }

    // Calcule le solde de chaque sac de l'utilisateur à partir des mouvements gardés.
    public Task<Dictionary<Guid, long>> SumBalancesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var balances = new Dictionary<Guid, long>();

            foreach (var bag in SavedBags.Where(bag => bag.UserId == userId))
            {
                balances.Add(bag.Id, CountBalance(bag.Id));
            }

            var savedMovement = MovementSavedAfterBalancesRead;
            if (savedMovement != null)
            {
                MovementSavedAfterBalancesRead = null;
                SavedMovements.Add(savedMovement);
                store.BagsLockVersion = store.BagsLockVersion + 1;
            }

            return Task.FromResult(balances);
        }
    }

    // Compte les mouvements gardés depuis cette date dont un côté est un sac de l'utilisateur.
    public Task<int> CountMovementsSinceAsync(Guid userId, DateTime since, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var userBagIds = SavedBags.Where(bag => bag.UserId == userId).Select(bag => bag.Id).ToList();
            var count = SavedMovements.Count(movement =>
                movement.MovedAt >= since
                && (IsIn(movement.SourceBagId, userBagIds) || IsIn(movement.DestinationBagId, userBagIds)));

            return Task.FromResult(count);
        }
    }

    // Donne la page demandée de l'historique, comme la vraie base : les plus récents d'abord, puis par identifiant.
    public Task<BagHistoryPage> FindHistoryAsync(Guid userId, Guid bagId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            if (!SavedBags.Any(bag => bag.Id == bagId && bag.UserId == userId))
            {
                return Task.FromResult(new BagHistoryPage(new List<BagHistoryItem>(), 0));
            }

            var movements = SavedMovements
                .Where(movement => movement.SourceBagId == bagId || movement.DestinationBagId == bagId)
                .OrderByDescending(movement => movement.MovedAt)
                .ThenByDescending(movement => movement.Id)
                .ToList();
            var items = new List<BagHistoryItem>();

            foreach (var movement in movements.Skip((page - 1) * pageSize).Take(pageSize))
            {
                var isIncoming = movement.DestinationBagId == bagId;
                var otherBagId = isIncoming ? movement.SourceBagId : movement.DestinationBagId;
                var otherBagName = SavedBags.SingleOrDefault(bag => bag.Id == otherBagId)?.Name;
                var amountInCents = isIncoming ? movement.AmountInCents : -movement.AmountInCents;
                items.Add(new BagHistoryItem(movement.Id, movement.MovedAt, amountInCents, otherBagId, otherBagName));
            }

            return Task.FromResult(new BagHistoryPage(items, movements.Count));
        }
    }

    // Lit le verrou des sacs : retient sa version au moment de cette lecture, et dit si le compte existe.
    public Task<bool> ReadBagsLockAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            lockVersionAtRead = store.BagsLockVersion;
            return Task.FromResult(SavedUsers.Any(saved => saved.Id == userId));
        }
    }

    // Cherche le compte gardé.
    public Task<User?> FindUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var user = SavedUsers.SingleOrDefault(saved => saved.Id == userId);

            // Une transaction annulée remet aussi le compte comme il était, par exemple le dernier mois des suggestions.
            if (user != null)
            {
                readUsers.Keep(user);
            }

            return Task.FromResult(user);
        }
    }

    // Note l'utilisateur dont le verrou des sacs sera écrit : les conflits de ce faux dépôt sont simulés par ses réglages. Comme la
    // vraie base, refuse un verrou qui n'a pas été lu.
    public void PrepareBagsLockCheck(Guid userId)
    {
        lock (pendingChangesLock)
        {
            if (lockVersionAtRead == null)
            {
                throw new InvalidOperationException("Le verrou de l'utilisateur doit être lu avant les contrôles qu'il protège.");
            }

            checkedLocks.Add(userId);
        }
    }

    // Garde le sac de côté : il ne sera gardé qu'avec les autres changements.
    public void PrepareBag(Bag bag)
    {
        lock (pendingChangesLock)
        {
            preparedBags.Add(bag);
        }
    }

    // Garde le mouvement de côté : il ne sera gardé qu'avec les autres changements.
    public void PrepareMovement(BagMovement movement)
    {
        lock (pendingChangesLock)
        {
            preparedMovements.Add(movement);
        }
    }

    // Garde la suppression de côté : elle ne sera faite qu'avec les autres changements.
    public void PrepareDeletion(Bag bag)
    {
        lock (pendingChangesLock)
        {
            preparedDeletions.Add(bag);
        }
    }

    // Aucune table de ce faux dépôt ne tombe en panne pendant un enregistrement.
    public void ThrowIfTableIsDown()
    {
    }

    // Décide si une autre requête écrit les mêmes lignes juste avant l'enregistrement, selon les réglages du test,
    // et prépare ce que cette autre requête aura écrit.
    public bool HasConcurrentChange()
    {
        lock (pendingChangesLock)
        {
            var changedBag = readBags.FindChangedSinceRead((copy, current) =>
                copy.Name != current.Name
                || copy.TargetAmountInCents != current.TargetAmountInCents
                || copy.TargetDate != current.TargetDate);
            // Un compte changé depuis sa lecture, par exemple le dernier mois des suggestions, est réécrit avec sa version,
            // comme un compte contrôlé.
            var changedUser = readUsers.FindChangedSinceRead((copy, current) => copy.LastSuggestionMonth != current.LastSuggestionMonth);
            var isUserWritten = checkedLocks.Count > 0 || changedUser != null;
            var isWriting = preparedBags.Count > 0
                || preparedMovements.Count > 0
                || preparedDeletions.Count > 0
                || isUserWritten
                || changedBag != null;

            // Le contrôle du verrou des sacs échoue si une autre requête l'a écrit depuis sa lecture.
            if (isUserWritten && lockVersionAtRead != store.BagsLockVersion)
            {
                return true;
            }

            var savedMovement = MovementSavedBeforeSave;
            if (savedMovement != null && isUserWritten)
            {
                MovementSavedBeforeSave = null;
                concurrentChanges = () => SavedMovements.Add(savedMovement);
                return true;
            }

            var createdBag = BagCreatedBeforeSave;
            if (createdBag != null && isUserWritten)
            {
                BagCreatedBeforeSave = null;
                concurrentChanges = () => SavedBags.Add(createdBag);
                return true;
            }

            if (BagDeletedBeforeSave is Guid deletedBagId && isWriting)
            {
                BagDeletedBeforeSave = null;
                concurrentChanges = () => DeleteLikeDatabase(deletedBagId);
                return true;
            }

            if (Conflicts > 0 && isWriting)
            {
                Conflicts = Conflicts - 1;
                return true;
            }

            return false;
        }
    }

    // Remet les sacs lus comme ils étaient, et oublie ce qui a été préparé.
    public void Rollback()
    {
        lock (pendingChangesLock)
        {
            readBags.RestoreAll();
            readUsers.RestoreAll();
            ClearTracking();
        }
    }

    // Écrit ce que l'autre requête simulée a enregistré.
    public void ApplyConcurrentChanges()
    {
        Action? changes;

        lock (pendingChangesLock)
        {
            changes = concurrentChanges;
            concurrentChanges = null;
        }

        if (changes != null)
        {
            lock (pendingChangesLock)
            {
                changes();
            }
        }
    }

    // Garde les sacs et les mouvements préparés, puis fait les suppressions préparées.
    public void Commit()
    {
        lock (pendingChangesLock)
        {
            SavedBags.AddRange(preparedBags);
            SavedMovements.AddRange(preparedMovements);
            CommittedLockChecks.AddRange(checkedLocks);

            foreach (var deletedBag in preparedDeletions)
            {
                DeleteLikeDatabase(deletedBag.Id);
            }

            ClearTracking();
        }
    }

    // Supprime le sac comme la vraie base : le déclencheur efface ses mouvements avec l'argent disponible,
    // puis ON DELETE SET NULL vide son côté dans les mouvements avec un autre sac.
    private void DeleteLikeDatabase(Guid bagId)
    {
        SavedBags.RemoveAll(bag => bag.Id == bagId);
        SavedMovements.RemoveAll(movement =>
            (movement.SourceBagId == bagId && movement.DestinationBagId == null)
            || (movement.DestinationBagId == bagId && movement.SourceBagId == null));

        foreach (var movement in SavedMovements)
        {
            if (movement.SourceBagId == bagId)
            {
                EntityValues.WriteProperty(movement, nameof(BagMovement.SourceBagId), null);
            }

            if (movement.DestinationBagId == bagId)
            {
                EntityValues.WriteProperty(movement, nameof(BagMovement.DestinationBagId), null);
            }
        }
    }

    // Calcule le solde d'un sac : les mouvements arrivés moins les mouvements partis.
    private long CountBalance(Guid bagId)
    {
        long balanceInCents = 0;

        foreach (var movement in SavedMovements)
        {
            if (movement.DestinationBagId == bagId)
            {
                balanceInCents = balanceInCents + movement.AmountInCents;
            }

            if (movement.SourceBagId == bagId)
            {
                balanceInCents = balanceInCents - movement.AmountInCents;
            }
        }

        return balanceInCents;
    }

    // Renvoie vrai si ce côté d'un mouvement est un de ces sacs.
    private static bool IsIn(Guid? bagId, List<Guid> bagIds)
    {
        return bagId is Guid id && bagIds.Contains(id);
    }

    // Oublie ce qui a été lu et préparé depuis le dernier enregistrement.
    private void ClearTracking()
    {
        preparedBags.Clear();
        preparedMovements.Clear();
        preparedDeletions.Clear();
        checkedLocks.Clear();
        readBags.Clear();
        readUsers.Clear();
        lockVersionAtRead = null;
    }
}
