using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Fakes;

// Remplace la vraie base dans les tests : garde les comptes et leurs liens en mémoire.
// Comme EF Core, il rend les objets gardés, que les règles des entités changent directement. Il garde aussi une copie
// de chaque objet lu : si l'enregistrement échoue, tout reprend ses valeurs, comme après une transaction annulée.
// Chaque vue (voir CreateView) a ses propres changements en attente, comme un DbContext, sur la même fausse base.
public class FakeUserAccountRepository : IUserAccountRepository, ITransactionalFakeRepository
{
    public const string FailureDetail = "detail-technique-de-la-panne-simulee";

    private readonly Store store;
    private readonly object pendingChangesLock;

    // La fausse base, commune à toutes les vues : ce qui est enregistré, ce que les tests vérifient, et les pannes et requêtes simulées.
    private sealed class Store
    {
        public object Gate { get; } = new object();

        public List<User> SavedUsers { get; set; } = new List<User>();

        public List<Category> SavedCategories { get; set; } = new List<Category>();

        public List<EmailToken> SavedEmailTokens { get; set; } = new List<EmailToken>();

        public bool IsDown { get; set; } = false;

        public bool FailsWhenReadingLinks { get; set; } = false;

        public Action<Guid>? BeforeFindById { get; set; } = null;

        public Action? BeforeListingErasures { get; set; } = null;

        public bool UseLinkBeforeSave { get; set; } = false;

        public int LinkUseConflicts { get; set; } = 0;

        public int SupportLinkTryConflicts { get; set; } = 0;

        public bool DeletionCancelledBeforeCheckedSave { get; set; } = false;

        public int ChannelChangeConflicts { get; set; } = 0;
    }

    private readonly ReadCopies<User> readAccounts = new ReadCopies<User>();
    private readonly ReadCopies<EmailToken> readTokens = new ReadCopies<EmailToken>();
    private readonly List<User> accountsUnderCheck = new List<User>();
    private readonly List<(User Account, List<Category> Categories)> preparedAccounts = new List<(User Account, List<Category> Categories)>();
    private readonly List<Guid> accountsLosingOldAddressLinks = new List<Guid>();
    private readonly List<Guid> accountsLosingAllLinks = new List<Guid>();
    private readonly List<User> accountsToErase = new List<User>();
    private Action? concurrentChanges = null;

    // Ce que la fausse base contient.
    public List<User> SavedUsers => store.SavedUsers;
    public List<Category> SavedCategories => store.SavedCategories;
    public List<EmailToken> SavedEmailTokens => store.SavedEmailTokens;

    // Simule une panne de la base : chaque recherche d'adresse échoue avec ce détail technique.
    public bool IsDown
    {
        get => store.IsDown;
        set => store.IsDown = value;
    }

    // Simule une panne de la base au moment de lire un lien.
    public bool FailsWhenReadingLinks
    {
        get => store.FailsWhenReadingLinks;
        set => store.FailsWhenReadingLinks = value;
    }

    // Agit juste avant chaque lecture d'un compte par son identifiant : simule une panne de la base pour ce compte, ou l'arrêt de
    // l'API pendant la lecture.
    public Action<Guid>? BeforeFindById
    {
        get => store.BeforeFindById;
        set => store.BeforeFindById = value;
    }

    // Agit juste avant la liste des comptes à effacer : simule une panne de la base, ou l'arrêt de l'API pendant la lecture.
    public Action? BeforeListingErasures
    {
        get => store.BeforeListingErasures;
        set => store.BeforeListingErasures = value;
    }

    // Les réglages qui suivent simulent une autre requête qui agit juste avant l'enregistrement de celle du test.

    // Une autre requête utilise le même lien juste avant l'enregistrement.
    public bool UseLinkBeforeSave
    {
        get => store.UseLinkBeforeSave;
        set => store.UseLinkBeforeSave = value;
    }

    // D'autres requêtes changent le compte juste avant l'utilisation du lien du support : un conflit chacune.
    public int LinkUseConflicts
    {
        get => store.LinkUseConflicts;
        set => store.LinkUseConflicts = value;
    }

    // D'autres requêtes comptent leur propre essai du mot de passe sur le même lien du support juste avant l'enregistrement :
    // un conflit chacune, et un essai de plus sur le lien (DD §4.1).
    public int SupportLinkTryConflicts
    {
        get => store.SupportLinkTryConflicts;
        set => store.SupportLinkTryConflicts = value;
    }

    // Une connexion annule la suppression d'un compte que cet enregistrement contrôle, ou efface, juste avant lui.
    public bool DeletionCancelledBeforeCheckedSave
    {
        get => store.DeletionCancelledBeforeCheckedSave;
        set => store.DeletionCancelledBeforeCheckedSave = value;
    }

    // Une autre requête change le compte dont cet enregistrement change le canal des alertes : la version du compte a changé.
    // Le nombre d'essais qui verront ce conflit.
    public int ChannelChangeConflicts
    {
        get => store.ChannelChangeConflicts;
        set => store.ChannelChangeConflicts = value;
    }

    // Crée une fausse base vide, et sa première vue.
    public FakeUserAccountRepository()
        : this(new Store())
    {
    }

    // Crée une vue sur cette fausse base.
    private FakeUserAccountRepository(Store store)
    {
        this.store = store;
        pendingChangesLock = store.Gate;
    }

    // Crée une autre vue sur la même fausse base, avec ses propres changements en attente.
    public FakeUserAccountRepository CreateView()
    {
        return new FakeUserAccountRepository(store);
    }

    // Donne en mémoire l'adresse copiée dans le profil de chacun de ces comptes Keycloak.
    public Task<Dictionary<Guid, string>> FindEmailCopiesAsync(IReadOnlyCollection<Guid> keycloakSubjects, CancellationToken cancellationToken = default)
    {
        if (IsDown)
        {
            throw new InvalidOperationException(FailureDetail);
        }

        return Task.FromResult(SavedUsers
            .Where(user => keycloakSubjects.Contains(user.KeycloakSubject))
            .ToDictionary(user => user.KeycloakSubject, user => user.Email));
    }

    // Donne en mémoire les profils Keycloak dont les CGU ont été acceptées avant cette date.
    public Task<Dictionary<Guid, Guid>> FindKeycloakProfilesCreatedBeforeAsync(DateTime createdBefore, CancellationToken cancellationToken = default)
    {
        if (IsDown)
        {
            throw new InvalidOperationException(FailureDetail);
        }

        return Task.FromResult(SavedUsers
            .Where(user => user.TermsAcceptedAt != null && user.TermsAcceptedAt < createdBefore)
            .ToDictionary(user => user.KeycloakSubject, user => user.Id));
    }

    // Cherche en mémoire le profil relié à ce compte Keycloak.
    public Task<User?> FindByKeycloakSubjectAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        if (IsDown)
        {
            throw new InvalidOperationException(FailureDetail);
        }

        foreach (var user in SavedUsers)
        {
            if (user.KeycloakSubject == keycloakSubject)
            {
                KeepCopy(user);
                return Task.FromResult<User?>(user);
            }
        }

        return Task.FromResult<User?>(null);
    }

    // Cherche en mémoire un compte par son identifiant.
    public Task<User?> FindByIdAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        BeforeFindById?.Invoke(accountId);

        if (IsDown)
        {
            throw new InvalidOperationException(FailureDetail);
        }

        foreach (var user in SavedUsers)
        {
            if (user.Id == accountId)
            {
                KeepCopy(user);
                return Task.FromResult<User?>(user);
            }
        }

        return Task.FromResult<User?>(null);
    }

    // Cherche en mémoire un jeton de ce type par son empreinte.
    public Task<EmailToken?> FindTokenAsync(string tokenHash, EmailTokenType tokenType, CancellationToken cancellationToken = default)
    {
        if (FailsWhenReadingLinks)
        {
            throw new InvalidOperationException(FailureDetail);
        }

        foreach (var token in SavedEmailTokens)
        {
            if (token.TokenHash == tokenHash
                && token.Type == tokenType)
            {
                KeepCopy(token);
                return Task.FromResult<EmailToken?>(token);
            }
        }

        return Task.FromResult<EmailToken?>(null);
    }

    // Garde de côté le nouveau compte et ses catégories : ils n'entreront en mémoire qu'avec les autres changements.
    public void PrepareNewAccount(User newAccount, List<Category> categories)
    {
        lock (pendingChangesLock)
        {
            preparedAccounts.Add((newAccount, categories));
        }
    }

    // Garde tout de suite le nouveau jeton en mémoire, et retire l'ancien du même type et du même compte.
    public Task ReplaceTokenAsync(EmailToken newToken, CancellationToken cancellationToken = default)
    {
        SavedEmailTokens.RemoveAll(token =>
            token.UserId == newToken.UserId
            && token.Type == newToken.Type);
        SavedEmailTokens.Add(newToken);
        return Task.CompletedTask;
    }

    // Garde de côté l'effacement des liens partis vers l'ancienne adresse : il ne se fera qu'avec les autres changements.
    public Task PrepareOldAddressLinksRemovalAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            accountsLosingOldAddressLinks.Add(accountId);
        }

        return Task.CompletedTask;
    }

    // Note le compte qui perdra tous ses liens à l'enregistrement.
    public Task PrepareAllLinksRemovalAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            accountsLosingAllLinks.Add(accountId);
        }

        return Task.CompletedTask;
    }

    // Donne les comptes dont la suppression est demandée à cette date ou avant, du plus ancien au plus récent.
    public Task<List<Guid>> FindAccountsToEraseAsync(DateTime requestedAtOrBefore, CancellationToken cancellationToken = default)
    {
        BeforeListingErasures?.Invoke();

        lock (pendingChangesLock)
        {
            var accountIds = SavedUsers
                .Where(user => user.DeletionRequestedAt != null && user.DeletionRequestedAt <= requestedAtOrBefore)
                .OrderBy(user => user.DeletionRequestedAt)
                .ThenBy(user => user.Id)
                .Select(user => user.Id)
                .ToList();
            return Task.FromResult(accountIds);
        }
    }

    // Note le compte à effacer à l'enregistrement. Il est contrôlé comme dans la vraie base : les conflits simulés le visent.
    public void PrepareErasure(User account)
    {
        lock (pendingChangesLock)
        {
            accountsToErase.Add(account);
            accountsUnderCheck.Add(account);
        }
    }

    // Note le compte à contrôler : les conflits simulés par les réglages de ce faux dépôt le visent.
    public void PrepareUnchangedCheck(User account)
    {
        lock (pendingChangesLock)
        {
            accountsUnderCheck.Add(account);
        }
    }

    // Aucune table de ce faux dépôt ne tombe en panne pendant un enregistrement.
    public void ThrowIfTableIsDown()
    {
    }

    // Décide si une autre requête change les mêmes lignes juste avant l'enregistrement, selon les réglages du test,
    // et prépare ce que cette autre requête aura écrit.
    public bool HasConcurrentChange()
    {
        lock (pendingChangesLock)
        {
            var usedToken = FindTokenUsedSinceRead();

            // Une autre requête compte son propre essai sur le même lien du support : le lien a changé de version.
            var triedToken = readTokens.FindChangedSinceRead((copy, current) => copy.PasswordTryCount != current.PasswordTryCount);
            if (triedToken != null && SupportLinkTryConflicts > 0)
            {
                SupportLinkTryConflicts = SupportLinkTryConflicts - 1;
                concurrentChanges = () => triedToken.CountPasswordTry();
                return true;
            }

            // Une autre requête utilise le même lien, à la même date.
            if (usedToken != null && usedToken.UsedAt is DateTime usedAt && UseLinkBeforeSave)
            {
                concurrentChanges = () => usedToken.MarkAsUsed(usedAt);
                return true;
            }

            // Une autre requête change le compte du lien qui vient de servir.
            if (usedToken != null && LinkUseConflicts > 0)
            {
                LinkUseConflicts = LinkUseConflicts - 1;
                return true;
            }

            // Une connexion annule la suppression du compte contrôlé juste avant l'enregistrement : la version du compte a changé.
            if (DeletionCancelledBeforeCheckedSave && accountsUnderCheck.Count > 0)
            {
                var checkedAccount = accountsUnderCheck[0];
                DeletionCancelledBeforeCheckedSave = false;
                concurrentChanges = () => checkedAccount.CancelDeletion();
                return true;
            }

            // Une autre requête change le compte dont le canal des alertes vient de changer.
            var channelAccount = readAccounts.FindChangedSinceRead((copy, account) => copy.NotificationChannel != account.NotificationChannel);
            if (channelAccount != null && ChannelChangeConflicts > 0)
            {
                ChannelChangeConflicts = ChannelChangeConflicts - 1;
                return true;
            }

            return false;
        }
    }

    // Remet les comptes et les liens lus comme ils étaient, et oublie le lien préparé.
    public void Rollback()
    {
        lock (pendingChangesLock)
        {
            readAccounts.RestoreAll();
            readTokens.RestoreAll();
            ClearTracking();
        }
    }

    // Écrit ce que l'autre requête simulée a enregistré.
    public void ApplyConcurrentChanges()
    {
        var changes = concurrentChanges;
        concurrentChanges = null;

        if (changes != null)
        {
            changes();
        }
    }

    // Garde les changements : le nouveau profil entre avec ses catégories, les liens partis vers une ancienne adresse ou d'un
    // compte fermé partent, et le compte effacé part avec ses liens.
    public void Commit()
    {
        lock (pendingChangesLock)
        {
            foreach (var (account, categories) in preparedAccounts)
            {
                SavedUsers.Add(account);
                SavedCategories.AddRange(categories);
            }

            foreach (var accountId in accountsLosingOldAddressLinks)
            {
                SavedEmailTokens.RemoveAll(token =>
                    token.UserId == accountId
                    && token.Type == EmailTokenType.TwoFactorDeactivation);
            }

            foreach (var accountId in accountsLosingAllLinks)
            {
                SavedEmailTokens.RemoveAll(token => token.UserId == accountId);
            }

            // Le compte effacé part avec ses liens, comme ON DELETE CASCADE dans la vraie base.
            foreach (var account in accountsToErase)
            {
                SavedUsers.Remove(account);
                SavedEmailTokens.RemoveAll(token => token.UserId == account.Id);
            }

            ClearTracking();
        }
    }

    // Garde une copie du compte tel qu'il est lu : il reprendra ces valeurs si l'enregistrement échoue.
    private void KeepCopy(User account)
    {
        lock (pendingChangesLock)
        {
            readAccounts.Keep(account);
        }
    }

    // Garde une copie du lien tel qu'il est lu : il reprendra ces valeurs si l'enregistrement échoue.
    private void KeepCopy(EmailToken token)
    {
        lock (pendingChangesLock)
        {
            readTokens.Keep(token);
        }
    }

    // Donne le lien qui a servi depuis sa lecture, ou null.
    private EmailToken? FindTokenUsedSinceRead()
    {
        return readTokens.FindChangedSinceRead((copy, token) => copy.UsedAt == null && token.UsedAt != null);
    }

    // Oublie les copies et ce qui était préparé : le prochain passage repart de ce qui est gardé.
    private void ClearTracking()
    {
        readAccounts.Clear();
        readTokens.Clear();
        preparedAccounts.Clear();
        accountsLosingOldAddressLinks.Clear();
        accountsLosingAllLinks.Clear();
        accountsToErase.Clear();
        accountsUnderCheck.Clear();
    }
}
