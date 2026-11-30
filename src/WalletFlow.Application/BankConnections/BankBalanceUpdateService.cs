using WalletFlow.Application.Security;
using WalletFlow.Application.Notifications;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Transactions;
using WalletFlow.Domain.AccountsAndCategories;

namespace WalletFlow.Application.BankConnections;

// Cas d'utilisation : les soldes et les opérations sont mis à jour à chaque ouverture de l'application, et jusqu'à 4 fois
// par jour en arrière-plan (GR Comptes). Si la banque ne répond pas, le dernier solde reste affiché avec sa date.
// Quand de nouvelles opérations arrivent, les seuils de budget de l'utilisateur sont vérifiés juste après.
public class BankBalanceUpdateService
{
    // Le temps laissé en tout aux lectures chez le prestataire quand l'utilisateur demande la mise à jour : chaque appel peut
    // attendre 30 secondes, et la page ne doit pas attendre une banque lente au-delà de celui-ci.
    public static readonly TimeSpan UserReadingDeadline = TimeSpan.FromSeconds(40);

    private readonly IBankDataProvider bankProvider;
    private readonly IBankConnectionRepository connectionRepository;
    private readonly IAttemptCounter attemptCounter;
    private readonly BankTransactionArrival transactionArrival;
    private readonly BudgetAlertService budgetAlerts;
    private readonly DatabaseChangesSavingService savingService;
    private readonly TimeProvider clock;

    // Reçoit le prestataire, l'accès aux connexions, la limite par utilisateur, l'arrivée des opérations,
    // la vérification des budgets, l'enregistrement avec réessai et l'horloge.
    public BankBalanceUpdateService(
        IBankDataProvider bankProvider,
        IBankConnectionRepository connectionRepository,
        IAttemptCounter attemptCounter,
        BankTransactionArrival transactionArrival,
        BudgetAlertService budgetAlerts,
        DatabaseChangesSavingService savingService,
        TimeProvider clock)
    {
        this.bankProvider = bankProvider;
        this.connectionRepository = connectionRepository;
        this.attemptCounter = attemptCounter;
        this.transactionArrival = transactionArrival;
        this.budgetAlerts = budgetAlerts;
        this.savingService = savingService;
        this.clock = clock;
    }

    // Met à jour toutes les connexions de l'utilisateur, qui est là : une fois par minute au plus (SS §6). Les lectures chez le
    // prestataire ont UserReadingDeadline en tout : une connexion qui n'a pas été lue à temps garde son dernier solde, avec sa
    // date, comme une banque qui ne répond pas, et la tâche de fond la mettra à jour.
    public async Task<BankUpdateResult> UpdateForUserAsync(Guid userId, UserPresence presence, CancellationToken cancellationToken = default)
    {
        if (!(await attemptCounter.TryCountAsync(AttemptLimits.BankUpdatePerUser, userId.ToString(), cancellationToken)).IsAccepted)
        {
            return new BankUpdateResult.TooManyUpdates();
        }

        var connections = await connectionRepository.FindConnectionsAsync(userId, cancellationToken);
        using var readingDeadline = new CancellationTokenSource(UserReadingDeadline, clock);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, readingDeadline.Token);

        foreach (var connection in connections)
        {
            if (readingDeadline.IsCancellationRequested)
            {
                break;
            }

            await ReadThenSaveAsync(connection.Id, presence, reading.Token, cancellationToken);
        }

        return new BankUpdateResult.Updated();
    }

    // Met à jour une connexion : lit sa session, ses soldes et ses opérations chez le prestataire, puis enregistre le résultat.
    // Sans l'utilisateur (presence null), la lecture compte dans les 4 lectures par jour de la banque.
    public async Task UpdateConnectionAsync(Guid connectionId, UserPresence? presence, CancellationToken cancellationToken = default)
    {
        await ReadThenSaveAsync(connectionId, presence, cancellationToken, cancellationToken);
    }

    // Lit la connexion chez le prestataire, avec le jeton des lectures, puis enregistre le résultat, avec celui de la requête. Une
    // lecture arrêtée par son délai, et non par la requête, ne change rien : le dernier solde reste, avec sa date.
    private async Task ReadThenSaveAsync(Guid connectionId, UserPresence? presence, CancellationToken readingToken, CancellationToken cancellationToken)
    {
        var connection = await connectionRepository.FindConnectionByIdAsync(connectionId, cancellationToken);

        if (connection == null || connection.Status == BankConnectionStatus.Expired)
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var readSessionId = connection.ExternalConnectionId;
        BankReading reading;

        try
        {
            reading = connection.HasAuthorizationEnded(now)
                ? new BankReading(BankReadingOutcome.SessionEnded, new Dictionary<Guid, int>(), new Dictionary<Guid, List<ReceivedTransaction>>())
                : await ReadBankAsync(connection, presence, UsersCalendar.FindToday(clock.GetUtcNow()), readingToken);
        }
        catch (OperationCanceledException) when (readingToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (reading.Outcome == BankReadingOutcome.TryLater)
        {
            return;
        }

        var addedCount = await savingService.SaveWithRetriesAsync(
            () => PrepareUpdateAsync(connectionId, readSessionId, reading, now, cancellationToken),
            0,
            cancellationToken);

        if (addedCount > 0)
        {
            await budgetAlerts.CheckAsync(connection.UserId, cancellationToken);
        }
    }

    // Lit chez le prestataire le solde et les opérations de chaque compte gardé, retrouvé dans la session par son identifiant stable.
    private async Task<BankReading> ReadBankAsync(BankConnection connection, UserPresence? presence, DateOnly today, CancellationToken cancellationToken = default)
    {
        var storedAccounts = await connectionRepository.FindAccountsAsync(new List<Guid> { connection.Id }, cancellationToken);
        var balances = new Dictionary<Guid, int>();
        var transactions = new Dictionary<Guid, List<ReceivedTransaction>>();

        try
        {
            var sessionAccounts = await bankProvider.ReadSessionAccountsAsync(connection.ExternalConnectionId, cancellationToken);

            foreach (var storedAccount in storedAccounts)
            {
                var sessionAccount = sessionAccounts.FirstOrDefault(account => account.StableId == storedAccount.ExternalAccountId);

                if (sessionAccount == null)
                {
                    continue;
                }

                var balance = ProvidedBalanceChoice.Choose(await bankProvider.ReadBalancesAsync(sessionAccount.Uid, presence, cancellationToken));

                if (balance != null)
                {
                    balances[storedAccount.Id] = balance.Value;
                }

                var receivedTransactions = await ReadTransactionsAsync(storedAccount.Id, sessionAccount.Uid, presence, today, cancellationToken);

                if (receivedTransactions != null)
                {
                    transactions[storedAccount.Id] = receivedTransactions;
                }
            }

            return new BankReading(BankReadingOutcome.Read, balances, transactions);
        }
        catch (BankProviderException exception) when (exception.Failure == BankProviderFailure.SessionEnded)
        {
            return new BankReading(BankReadingOutcome.SessionEnded, balances, transactions);
        }
        catch (BankProviderException exception) when (exception.Failure == BankProviderFailure.RateLimited)
        {
            return new BankReading(BankReadingOutcome.TryLater, balances, transactions);
        }
        catch (BankProviderException)
        {
            return new BankReading(BankReadingOutcome.BankFailed, balances, transactions);
        }
    }

    // Lit les opérations du compte depuis le jour choisi. Si la banque refuse ou ne répond pas pour les opérations,
    // le solde déjà lu est quand même enregistré : les opérations arriveront à la mise à jour suivante, qui repart
    // de la dernière opération gardée. Une session finie, elle, fait expirer toute la connexion.
    private async Task<List<ReceivedTransaction>?> ReadTransactionsAsync(Guid accountId, string accountUid, UserPresence? presence, DateOnly today, CancellationToken cancellationToken = default)
    {
        var startDate = await transactionArrival.ChooseReadingStartAsync(accountId, today, cancellationToken);

        try
        {
            return TransactionReception.Receive(await bankProvider.ReadTransactionsAsync(accountUid, startDate, presence, cancellationToken));
        }
        catch (BankProviderException exception) when (exception.Failure != BankProviderFailure.SessionEnded)
        {
            return null;
        }
    }

    // Un passage : relit la connexion, puis note ce que la lecture a donné. Une connexion supprimée ou renouvelée entre-temps
    // n'est pas touchée : ce qui a été lu appartenait à son ancienne session. Renvoie le nombre d'opérations nouvelles.
    private async Task<PreparedChanges<int>> PrepareUpdateAsync(Guid connectionId, string readSessionId, BankReading reading, DateTime now, CancellationToken cancellationToken = default)
    {
        var connection = await connectionRepository.FindConnectionByIdAsync(connectionId, cancellationToken);

        if (connection == null
            || connection.ExternalConnectionId != readSessionId
            || connection.Status == BankConnectionStatus.Expired)
        {
            return PreparedChanges<int>.NothingToSave(0);
        }

        if (reading.Outcome == BankReadingOutcome.SessionEnded)
        {
            connection.MarkExpired();
            return PreparedChanges<int>.SaveThenReturn(0);
        }

        if (reading.Outcome == BankReadingOutcome.BankFailed)
        {
            connection.RecordBankFailure();
            return PreparedChanges<int>.SaveThenReturn(0);
        }

        var accounts = await connectionRepository.FindAccountsAsync(new List<Guid> { connectionId }, cancellationToken);
        var addedCount = 0;

        foreach (var account in accounts)
        {
            if (reading.Balances.TryGetValue(account.Id, out var balanceInCents))
            {
                account.UpdateBalance(balanceInCents, now);
            }

            if (reading.Transactions.TryGetValue(account.Id, out var receivedTransactions))
            {
                addedCount = addedCount + await transactionArrival.PrepareNewTransactionsAsync(connection.UserId, account.Id, receivedTransactions, cancellationToken);
            }
        }

        connection.RecordSuccessfulUpdate();
        return PreparedChanges<int>.SaveThenReturn(addedCount);
    }

    // Ce que la lecture chez le prestataire a donné : les soldes lus et les opérations reçues, par compte.
    private sealed record BankReading(
        BankReadingOutcome Outcome,
        Dictionary<Guid, int> Balances,
        Dictionary<Guid, List<ReceivedTransaction>> Transactions);

    // Les issues d'une lecture chez le prestataire.
    private enum BankReadingOutcome
    {
        Read,          // les soldes et les opérations sont lus
        SessionEnded,  // l'autorisation est finie ou retirée : la connexion expire
        BankFailed,    // la banque ou le prestataire ne répond pas : la connexion passe en erreur
        TryLater       // la banque refuse pour l'instant : rien ne change, le prochain passage réessaiera
    }
}
