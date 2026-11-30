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

        public List<DateTime> CleanupDates { get; set; } = new List<DateTime>();

        public int EmailSearchCount { get; set; } = 0;

        public int LoginCounterSaveCount { get; set; } = 0;

        public bool IsDown { get; set; } = false;

        public bool FailsDuringCleanup { get; set; } = false;

        public bool FailsWhenReadingLinks { get; set; } = false;

        public Action<Guid>? BeforeFindById { get; set; } = null;

        public Action? BeforeListingErasures { get; set; } = null;

        public User? ConcurrentAccount { get; set; } = null;

        public bool ConfirmBeforePasswordChange { get; set; } = false;

        public bool ReplaceTokenBeforeConfirmation { get; set; } = false;

        public bool UseLinkBeforeSave { get; set; } = false;

        public int LinkUseConflicts { get; set; } = 0;

        public int RegistrationConflicts { get; set; } = 0;

        public int LoginCounterConflicts { get; set; } = 0;

        public int SupportLinkTryConflicts { get; set; } = 0;

        public int? SearchesBeforeAccountDisappears { get; set; } = null;

        public bool DeletionCancelledBeforeCheckedSave { get; set; } = false;

        public User? AccountTakingNewEmailBeforeSave { get; set; } = null;

        public string? PasswordChangedBeforeCheckedSave { get; set; } = null;

        public long? AuthenticatorStepUsedBeforeSave { get; set; } = null;

        public int ChannelChangeConflicts { get; set; } = 0;
    }

    private readonly ReadCopies<User> readAccounts = new ReadCopies<User>();
    private readonly ReadCopies<EmailToken> readTokens = new ReadCopies<EmailToken>();
    private readonly List<User> accountsUnderCheck = new List<User>();
    private readonly List<(User Account, List<Category> Categories)> preparedAccounts = new List<(User Account, List<Category> Categories)>();
    private readonly List<Guid> accountsLosingSignupLinks = new List<Guid>();
    private readonly List<Guid> accountsLosingOldAddressLinks = new List<Guid>();
    private readonly List<Guid> accountsLosingAllLinks = new List<Guid>();
    private readonly List<User> accountsToErase = new List<User>();
    private Action? concurrentChanges = null;

    // Ce que la fausse base contient.
    public List<User> SavedUsers => store.SavedUsers;
    public List<Category> SavedCategories => store.SavedCategories;
    public List<EmailToken> SavedEmailTokens => store.SavedEmailTokens;

    // Ce que les tests vérifient : les passages du nettoyage, les recherches par adresse et les essais enregistrés.
    public List<DateTime> CleanupDates => store.CleanupDates;
    public int EmailSearchCount
    {
        get => store.EmailSearchCount;
        private set => store.EmailSearchCount = value;
    }
    public int LoginCounterSaveCount
    {
        get => store.LoginCounterSaveCount;
        private set => store.LoginCounterSaveCount = value;
    }

    // Simule une panne de la base : chaque recherche d'adresse échoue avec ce détail technique.
    public bool IsDown
    {
        get => store.IsDown;
        set => store.IsDown = value;
    }

    // Simule une panne de la base pendant l'effacement des comptes non confirmés.
    public bool FailsDuringCleanup
    {
        get => store.FailsDuringCleanup;
        set => store.FailsDuringCleanup = value;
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

    // Une autre inscription prend la même adresse juste après la recherche.
    public User? ConcurrentAccount
    {
        get => store.ConcurrentAccount;
        set => store.ConcurrentAccount = value;
    }

    // Une confirmation arrive juste avant le remplacement du mot de passe.
    public bool ConfirmBeforePasswordChange
    {
        get => store.ConfirmBeforePasswordChange;
        set => store.ConfirmBeforePasswordChange = value;
    }

    // Une nouvelle inscription remplace le lien juste avant la confirmation.
    public bool ReplaceTokenBeforeConfirmation
    {
        get => store.ReplaceTokenBeforeConfirmation;
        set => store.ReplaceTokenBeforeConfirmation = value;
    }

    // Une autre requête utilise le même lien juste avant l'enregistrement.
    public bool UseLinkBeforeSave
    {
        get => store.UseLinkBeforeSave;
        set => store.UseLinkBeforeSave = value;
    }

    // D'autres requêtes changent le compte juste avant l'utilisation d'un lien de déblocage ou de récupération : un conflit chacune.
    public int LinkUseConflicts
    {
        get => store.LinkUseConflicts;
        set => store.LinkUseConflicts = value;
    }

    // D'autres requêtes changent l'adresse juste avant l'enregistrement d'une inscription : un conflit chacune.
    public int RegistrationConflicts
    {
        get => store.RegistrationConflicts;
        set => store.RegistrationConflicts = value;
    }

    // D'autres requêtes comptent leur essai juste avant l'enregistrement : un conflit chacune.
    public int LoginCounterConflicts
    {
        get => store.LoginCounterConflicts;
        set => store.LoginCounterConflicts = value;
    }

    // D'autres requêtes comptent leur propre essai du mot de passe sur le même lien du support juste avant l'enregistrement :
    // un conflit chacune, et un essai de plus sur le lien (DD §4.2).
    public int SupportLinkTryConflicts
    {
        get => store.SupportLinkTryConflicts;
        set => store.SupportLinkTryConflicts = value;
    }

    // Le compte est effacé pendant la connexion : au-delà de ce nombre de recherches par identifiant, il n'existe plus.
    public int? SearchesBeforeAccountDisappears
    {
        get => store.SearchesBeforeAccountDisappears;
        set => store.SearchesBeforeAccountDisappears = value;
    }

    // Une connexion annule la suppression d'un compte que cet enregistrement contrôle, ou efface, juste avant lui.
    public bool DeletionCancelledBeforeCheckedSave
    {
        get => store.DeletionCancelledBeforeCheckedSave;
        set => store.DeletionCancelledBeforeCheckedSave = value;
    }

    // Un autre compte prend la nouvelle adresse juste avant l'enregistrement d'un changement d'adresse.
    public User? AccountTakingNewEmailBeforeSave
    {
        get => store.AccountTakingNewEmailBeforeSave;
        set => store.AccountTakingNewEmailBeforeSave = value;
    }

    // Une récupération donne ce nouveau mot de passe à un compte juste avant un enregistrement qui le contrôle
    // (voir PrepareUnchangedCheck). Un compte qui n'est ni changé ni contrôlé n'est pas réécrit : il ne voit pas ce conflit.
    public string? PasswordChangedBeforeCheckedSave
    {
        get => store.PasswordChangedBeforeCheckedSave;
        set => store.PasswordChangedBeforeCheckedSave = value;
    }

    // Une autre requête se sert du même code de l'application, de ce pas de temps, juste avant un enregistrement qui contrôle le
    // compte, ou qui note ou oublie le pas de son dernier code : la version du compte a changé.
    public long? AuthenticatorStepUsedBeforeSave
    {
        get => store.AuthenticatorStepUsedBeforeSave;
        set => store.AuthenticatorStepUsedBeforeSave = value;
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

    // Cherche en mémoire le compte qui utilise cette adresse.
    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        if (IsDown)
        {
            throw new InvalidOperationException(FailureDetail);
        }

        EmailSearchCount = EmailSearchCount + 1;

        foreach (var user in SavedUsers)
        {
            if (user.Email == email)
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

        if (SearchesBeforeAccountDisappears == 0)
        {
            return Task.FromResult<User?>(null);
        }

        SearchesBeforeAccountDisappears = SearchesBeforeAccountDisappears - 1;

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

    // Garde de côté l'effacement des liens de confirmation du compte : il ne se fera qu'avec les autres changements.
    public Task PrepareConfirmationLinksRemovalAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            accountsLosingSignupLinks.Add(accountId);
        }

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

    // Donne les comptes dont le secret ne commence pas par ce début, dans l'ordre de leur identifiant, après celui-ci.
    public Task<List<Guid>> FindAccountsWithOtherTotpKeyAsync(
        string currentKeyPrefix,
        Guid? afterUserId,
        int count,
        CancellationToken cancellationToken = default)
    {
        lock (pendingChangesLock)
        {
            var accountIds = SavedUsers
                .Where(user => user.EncryptedTotpSecret != null && !user.EncryptedTotpSecret.StartsWith(currentKeyPrefix, StringComparison.Ordinal))
                .Where(user => afterUserId == null || user.Id.CompareTo(afterUserId.Value) > 0)
                .OrderBy(user => user.Id)
                .Select(user => user.Id)
                .Take(count)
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

    // Garde la date du passage. La vraie règle d'effacement est testée sur la vraie base.
    public Task<int> DeleteExpiredUnconfirmedAccountsAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        if (FailsDuringCleanup)
        {
            throw new InvalidOperationException(FailureDetail);
        }

        CleanupDates.Add(now);
        return Task.FromResult(0);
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
            var countedAccount = FindAccountCountedSinceRead();

            // Une autre inscription prend l'adresse du nouveau compte juste avant son enregistrement : l'unicité de l'adresse le refuse.
            if (preparedAccounts.Count > 0 && ConcurrentAccount is User concurrentAccount)
            {
                ConcurrentAccount = null;
                concurrentChanges = () => SavedUsers.Add(concurrentAccount);
                return true;
            }

            // Une autre requête change l'adresse que cette inscription enregistre.
            if ((preparedAccounts.Count > 0 || accountsLosingSignupLinks.Count > 0) && RegistrationConflicts > 0)
            {
                RegistrationConflicts = RegistrationConflicts - 1;
                return true;
            }

            // Une confirmation passe avant le nouveau mot de passe d'une nouvelle inscription.
            if (accountsLosingSignupLinks.Count > 0 && ConfirmBeforePasswordChange)
            {
                var accountId = accountsLosingSignupLinks[0];
                concurrentChanges = () => ConfirmLikeOtherRequest(accountId);
                return true;
            }

            // Une nouvelle inscription remplace le lien de confirmation qui vient de servir.
            if (usedToken != null && usedToken.Type == EmailTokenType.SignupConfirmation && ReplaceTokenBeforeConfirmation)
            {
                return true;
            }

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

            // Une autre requête compte son propre essai de connexion sur le même compte.
            if (countedAccount != null && LoginCounterConflicts > 0)
            {
                LoginCounterConflicts = LoginCounterConflicts - 1;
                concurrentChanges = () => CountAttemptLikeOtherRequest(countedAccount);
                return true;
            }

            // Une récupération change le mot de passe d'un compte que cet enregistrement contrôle, juste avant lui.
            if (PasswordChangedBeforeCheckedSave is string newPasswordHash && accountsUnderCheck.Count > 0)
            {
                var checkedAccount = accountsUnderCheck[0];
                PasswordChangedBeforeCheckedSave = null;
                concurrentChanges = () => checkedAccount.ReplacePasswordHash(newPasswordHash);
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

            // Une autre requête se sert du même code de l'application juste avant l'enregistrement : elle a noté son pas sur le compte.
            var steppedAccount = readAccounts.FindChangedSinceRead((copy, account) => copy.LastAuthenticatorStep != account.LastAuthenticatorStep)
                ?? accountsUnderCheck.FirstOrDefault();
            if (AuthenticatorStepUsedBeforeSave is long usedStep && steppedAccount != null)
            {
                AuthenticatorStepUsedBeforeSave = null;
                concurrentChanges = () => steppedAccount.UseAuthenticatorStep(usedStep);
                return true;
            }

            // Un autre compte prend la nouvelle adresse juste avant l'enregistrement du changement : la base refuserait l'adresse en double.
            var otherAccount = AccountTakingNewEmailBeforeSave;
            if (otherAccount != null && FindAccountWithNewEmailSinceRead() != null)
            {
                AccountTakingNewEmailBeforeSave = null;
                concurrentChanges = () => SavedUsers.Add(otherAccount);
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

    // Garde les changements : le nouveau compte entre avec ses catégories, les anciens liens de confirmation partent, et l'essai
    // compté est noté.
    public void Commit()
    {
        lock (pendingChangesLock)
        {
            if (FindAccountCountedSinceRead() != null)
            {
                LoginCounterSaveCount = LoginCounterSaveCount + 1;
            }

            foreach (var (account, categories) in preparedAccounts)
            {
                SavedUsers.Add(account);
                SavedCategories.AddRange(categories);
            }

            foreach (var accountId in accountsLosingSignupLinks)
            {
                SavedEmailTokens.RemoveAll(token =>
                    token.UserId == accountId
                    && token.Type == EmailTokenType.SignupConfirmation);
            }

            foreach (var accountId in accountsLosingOldAddressLinks)
            {
                SavedEmailTokens.RemoveAll(token =>
                    token.UserId == accountId
                    && (token.Type == EmailTokenType.PasswordRecovery
                        || token.Type == EmailTokenType.AccountUnlock
                        || token.Type == EmailTokenType.TwoFactorDeactivation));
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

    // Donne le compte dont un essai de connexion a été compté depuis sa lecture, ou null.
    // Une connexion réussie ou un déblocage remettent le compteur à zéro : ce ne sont pas des essais comptés.
    private User? FindAccountCountedSinceRead()
    {
        return readAccounts.FindChangedSinceRead((copy, account) =>
            account.FailedLoginAttemptCount != copy.FailedLoginAttemptCount
            && account.FailedLoginAttemptCount > 0);
    }

    // Donne le compte dont l'adresse a changé depuis sa lecture, ou null.
    private User? FindAccountWithNewEmailSinceRead()
    {
        return readAccounts.FindChangedSinceRead((copy, account) => account.Email != copy.Email);
    }

    // L'autre requête a confirmé ce compte.
    private void ConfirmLikeOtherRequest(Guid accountId)
    {
        foreach (var user in SavedUsers)
        {
            if (user.Id == accountId)
            {
                user.ConfirmEmail();
            }
        }
    }

    // L'autre requête a compté son propre essai sur ce compte : un essai de plus que ce que cette requête avait lu.
    private static void CountAttemptLikeOtherRequest(User account)
    {
        EntityValues.WriteProperty(
            account,
            nameof(User.FailedLoginAttemptCount),
            (short)(account.FailedLoginAttemptCount + 1));
    }

    // Oublie les copies et ce qui était préparé : le prochain passage repart de ce qui est gardé.
    private void ClearTracking()
    {
        readAccounts.Clear();
        readTokens.Clear();
        preparedAccounts.Clear();
        accountsLosingSignupLinks.Clear();
        accountsLosingOldAddressLinks.Clear();
        accountsLosingAllLinks.Clear();
        accountsToErase.Clear();
        accountsUnderCheck.Clear();
    }
}
