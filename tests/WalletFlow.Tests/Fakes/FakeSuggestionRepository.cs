using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Fakes;

// Remplace la vraie base dans les tests : garde les stratégies d'économies et leurs économies réalisées en mémoire. Ce qui est
// préparé n'est gardé qu'avec les autres changements (voir FakeDatabaseUnitOfWork). Le verrou des stratégies a une version,
// comme xmin dans la vraie base : son contrôle échoue si une autre requête l'a écrit depuis sa lecture. Les requêtes SQL
// elles-mêmes sont testées sur la vraie base (SuggestionRepositoryTests). Chaque vue (voir CreateView) a ses propres
// changements en attente, comme un DbContext, sur la même fausse base.
public class FakeSuggestionRepository : ISuggestionRepository, ITransactionalFakeRepository
{
    private readonly Store store;
    private readonly object pendingChangesLock;

    // La fausse base, commune à toutes les vues : ce qui est enregistré, la version du verrou, ce que les tests vérifient, et
    // les pannes et requêtes simulées.
    private sealed class Store
    {
        public object Gate { get; } = new object();

        public List<User> SavedUsers { get; set; } = new List<User>();

        public List<SavingsSuggestion> SavedSuggestions { get; set; } = new List<SavingsSuggestion>();

        public List<RealizedSaving> SavedRealizedSavings { get; set; } = new List<RealizedSaving>();

        public List<Guid> CommittedLockChecks { get; set; } = new List<Guid>();

        public Action? OtherRequestBeforeSave { get; set; } = null;

        public int Conflicts { get; set; } = 0;

        public FakeTransactionRepository? Transactions { get; set; } = null;

        public Guid? FailingUserId { get; set; } = null;

        public bool FailsWhenListingUsers { get; set; } = false;

        public int StrategiesLockVersion { get; set; } = 0;
    }

    private readonly List<SavingsSuggestion> preparedSuggestions = new List<SavingsSuggestion>();
    private readonly List<RealizedSaving> preparedSavings = new List<RealizedSaving>();
    private readonly List<SavingsSuggestion> preparedDeletions = new List<SavingsSuggestion>();
    private readonly List<Guid> checkedLocks = new List<Guid>();
    private readonly ReadCopies<SavingsSuggestion> readSuggestions = new ReadCopies<SavingsSuggestion>();
    private readonly ReadCopies<User> readUsers = new ReadCopies<User>();
    private Action? concurrentChanges = null;

    // La version du verrou des stratégies lue par cette vue. Celle de la base (Store.StrategiesLockVersion), comme xmin dans la
    // vraie base, change à chaque enregistrement qui écrit ce verrou.
    private int? lockVersionAtRead = null;

    // Ce que la fausse base contient.
    public List<User> SavedUsers => store.SavedUsers;
    public List<SavingsSuggestion> SavedSuggestions => store.SavedSuggestions;
    public List<RealizedSaving> SavedRealizedSavings => store.SavedRealizedSavings;

    // Ce que les tests vérifient : les utilisateurs dont le verrou des stratégies a été écrit par un enregistrement réussi.
    public List<Guid> CommittedLockChecks => store.CommittedLockChecks;

    // Simule une autre requête qui enregistre ces changements juste avant le prochain enregistrement qui écrit une stratégie :
    // par exemple une réponse à la même stratégie, ou un calcul du même mois. L'enregistrement en cours échoue alors.
    public Action? OtherRequestBeforeSave
    {
        get => store.OtherRequestBeforeSave;
        set => store.OtherRequestBeforeSave = value;
    }

    // Simule d'autres requêtes qui écrivent les mêmes lignes juste avant chaque enregistrement : un conflit chacune.
    public int Conflicts
    {
        get => store.Conflicts;
        set => store.Conflicts = value;
    }

    // Le faux dépôt des opérations, où se voit qu'un utilisateur en a au moins une. Sans lui, aucun utilisateur n'en a.
    public FakeTransactionRepository? Transactions
    {
        get => store.Transactions;
        set => store.Transactions = value;
    }

    // Simule une panne de la base pour les stratégies de cet utilisateur : les lire échoue.
    public Guid? FailingUserId
    {
        get => store.FailingUserId;
        set => store.FailingUserId = value;
    }

    // Simule une panne de la base pendant la recherche des utilisateurs à calculer.
    public bool FailsWhenListingUsers
    {
        get => store.FailsWhenListingUsers;
        set => store.FailsWhenListingUsers = value;
    }

    // Crée une fausse base sans compte, et sa première vue.
    public FakeSuggestionRepository()
        : this(new Store())
    {
    }

    // Crée une fausse base qui partage cette liste de comptes, par exemple avec le faux dépôt des comptes, et sa première vue.
    public FakeSuggestionRepository(List<User> savedUsers)
        : this(new Store { SavedUsers = savedUsers })
    {
    }

    // Crée une vue sur cette fausse base.
    private FakeSuggestionRepository(Store store)
    {
        this.store = store;
        pendingChangesLock = store.Gate;
    }

    // Crée une autre vue sur la même fausse base, avec ses propres changements en attente.
    public FakeSuggestionRepository CreateView()
    {
        return new FakeSuggestionRepository(store);
    }

    // Lit le verrou des stratégies : note sa version, et dit si le compte existe.
    public Task<bool> ReadStrategiesLockAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            lockVersionAtRead = store.StrategiesLockVersion;
            return Task.FromResult(SavedUsers.Any(saved => saved.Id == userId));
        }
    }

    // Note l'utilisateur dont le verrou des stratégies sera écrit. Comme la vraie base, refuse un verrou qui n'a pas été lu.
    public void PrepareStrategiesLockCheck(Guid userId)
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

    // Cherche le compte gardé. Une transaction annulée le remet comme il était, par exemple son dernier mois calculé.
    public Task<User?> FindUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var user = SavedUsers.SingleOrDefault(saved => saved.Id == userId);

            if (user != null)
            {
                readUsers.Keep(user);
            }

            return Task.FromResult(user);
        }
    }

    // Donne les stratégies gardées pour cet utilisateur.
    public Task<List<SavingsSuggestion>> FindAllAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == FailingUserId)
        {
            throw new InvalidOperationException("Panne simulée des stratégies de cet utilisateur.");
        }

        lock (pendingChangesLock)
        {
            var suggestions = SavedSuggestions.Where(suggestion => suggestion.UserId == userId).ToList();

            foreach (var suggestion in suggestions)
            {
                readSuggestions.Keep(suggestion);
            }

            return Task.FromResult(suggestions);
        }
    }

    // Cherche la stratégie parmi celles de l'utilisateur.
    public Task<SavingsSuggestion?> FindAsync(Guid userId, Guid suggestionId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var suggestion = SavedSuggestions.SingleOrDefault(saved => saved.Id == suggestionId && saved.UserId == userId);

            if (suggestion != null)
            {
                readSuggestions.Keep(suggestion);
            }

            return Task.FromResult(suggestion);
        }
    }

    // Donne les utilisateurs gardés dont ce mois attend son calcul, dans l'ordre de leur identifiant comme la vraie base :
    // PostgreSQL range les uuid octet par octet, comme cette comparaison de leur texte.
    public async Task<List<Guid>> FindUsersToCalculateAsync(DateOnly month, Guid? afterUserId, int count, CancellationToken cancellationToken = default)
    {
        if (FailsWhenListingUsers)
        {
            throw new InvalidOperationException("Panne simulée de la recherche des utilisateurs.");
        }

        List<User> users;

        lock (pendingChangesLock)
        {
            users = SavedUsers.ToList();
        }

        var dueUsers = new List<Guid>();

        foreach (var user in users)
        {
            var hasTransaction = Transactions != null && await Transactions.FindEarliestDateAsync(user.Id, null, cancellationToken) != null;
            var isDue = user.IsEmailConfirmed
                && user.DeletionRequestedAt == null
                && (user.LastSuggestionMonth == null || user.LastSuggestionMonth < month)
                && hasTransaction
                && (afterUserId == null || string.CompareOrdinal(user.Id.ToString(), afterUserId.Value.ToString()) > 0);

            if (isDue)
            {
                dueUsers.Add(user.Id);
            }
        }

        return dueUsers
            .OrderBy(userId => userId.ToString(), StringComparer.Ordinal)
            .Take(count)
            .ToList();
    }

    // Donne les économies gardées des stratégies de l'utilisateur.
    public Task<List<RealizedSaving>> FindRealizedSavingsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var suggestionIds = SavedSuggestions.Where(suggestion => suggestion.UserId == userId).Select(suggestion => suggestion.Id).ToList();

            return Task.FromResult(SavedRealizedSavings.Where(saving => suggestionIds.Contains(saving.SuggestionId)).ToList());
        }
    }

    // Additionne les économies gardées des stratégies acceptées de l'utilisateur.
    public Task<long> SumSavedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var acceptedIds = SavedSuggestions
                .Where(suggestion => suggestion.UserId == userId && suggestion.Status == SuggestionStatus.Accepted)
                .Select(suggestion => suggestion.Id)
                .ToList();

            return Task.FromResult(SavedRealizedSavings
                .Where(saving => acceptedIds.Contains(saving.SuggestionId))
                .Sum(saving => (long)saving.AmountInCents));
        }
    }

    // Efface tout de suite les stratégies ignorées à ce moment ou avant, comme la vraie base.
    public Task<int> DeleteIgnoredBeforeAsync(DateTime ignoredBefore, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var deleted = SavedSuggestions
                .Where(suggestion => suggestion.Status == SuggestionStatus.Ignored && suggestion.StatusChangedAt <= ignoredBefore)
                .ToList();

            foreach (var suggestion in deleted)
            {
                DeleteLikeDatabase(suggestion);
            }

            return Task.FromResult(deleted.Count);
        }
    }

    // Garde la stratégie de côté : elle ne sera gardée qu'avec les autres changements.
    public void PrepareSuggestion(SavingsSuggestion suggestion)
    {
        lock (pendingChangesLock)
        {
            preparedSuggestions.Add(suggestion);
        }
    }

    // Garde l'économie de côté : elle ne sera gardée qu'avec les autres changements.
    public void PrepareRealizedSaving(RealizedSaving saving)
    {
        lock (pendingChangesLock)
        {
            preparedSavings.Add(saving);
        }
    }

    // Garde l'effacement de côté : il ne sera fait qu'avec les autres changements.
    public void PrepareDeletion(SavingsSuggestion suggestion)
    {
        lock (pendingChangesLock)
        {
            preparedDeletions.Add(suggestion);
        }
    }

    // Aucune table de ce faux dépôt ne tombe en panne pendant un enregistrement.
    public void ThrowIfTableIsDown()
    {
    }

    // Décide si une autre requête écrit les mêmes lignes juste avant l'enregistrement, selon les réglages du test. Comme la
    // vraie base, une économie déjà gardée pour cette stratégie et ce mois bute sur la clé primaire : c'est aussi un conflit.
    public bool HasConcurrentChange()
    {
        lock (pendingChangesLock)
        {
            var answeredSuggestion = readSuggestions.FindChangedSinceRead((copy, current) =>
                copy.Status != current.Status || copy.StatusChangedAt != current.StatusChangedAt);
            // Un compte changé depuis sa lecture, son dernier mois calculé, est réécrit avec sa version, comme un verrou contrôlé.
            var changedUser = readUsers.FindChangedSinceRead((copy, current) => copy.LastSuggestionMonth != current.LastSuggestionMonth);
            var isUserWritten = checkedLocks.Count > 0 || changedUser != null;
            var isWriting = preparedSuggestions.Count > 0
                || preparedSavings.Count > 0
                || preparedDeletions.Count > 0
                || answeredSuggestion != null
                || isUserWritten;

            // Le contrôle du verrou des stratégies échoue si une autre requête l'a écrit depuis sa lecture.
            if (checkedLocks.Count > 0 && lockVersionAtRead != store.StrategiesLockVersion)
            {
                return true;
            }

            var isDuplicate = preparedSavings.Any(prepared => SavedRealizedSavings.Any(saved =>
                saved.SuggestionId == prepared.SuggestionId && saved.Month == prepared.Month));
            if (isDuplicate)
            {
                return true;
            }

            var otherRequest = OtherRequestBeforeSave;
            if (otherRequest != null && isWriting)
            {
                OtherRequestBeforeSave = null;
                concurrentChanges = otherRequest;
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

    // Remet les stratégies et les comptes lus comme ils étaient, et oublie ce qui a été préparé.
    public void Rollback()
    {
        lock (pendingChangesLock)
        {
            readSuggestions.RestoreAll();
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

        changes?.Invoke();
    }

    // Garde les stratégies et les économies préparées, fait les effacements préparés, puis change la version du verrou écrit.
    public void Commit()
    {
        lock (pendingChangesLock)
        {
            SavedSuggestions.AddRange(preparedSuggestions);
            SavedRealizedSavings.AddRange(preparedSavings);

            foreach (var deleted in preparedDeletions)
            {
                DeleteLikeDatabase(deleted);
            }

            if (checkedLocks.Count > 0)
            {
                CommittedLockChecks.AddRange(checkedLocks);
                store.StrategiesLockVersion = store.StrategiesLockVersion + 1;
            }

            ClearTracking();
        }
    }

    // Efface la stratégie comme la vraie base : ses économies réalisées partent avec elle (ON DELETE CASCADE).
    private void DeleteLikeDatabase(SavingsSuggestion suggestion)
    {
        SavedSuggestions.Remove(suggestion);
        SavedRealizedSavings.RemoveAll(saving => saving.SuggestionId == suggestion.Id);
    }

    // Oublie ce qui a été lu et préparé depuis le dernier enregistrement.
    private void ClearTracking()
    {
        preparedSuggestions.Clear();
        preparedSavings.Clear();
        preparedDeletions.Clear();
        checkedLocks.Clear();
        readSuggestions.Clear();
        readUsers.Clear();
        lockVersionAtRead = null;
    }
}
