using WalletFlow.Application.BankConnections;

namespace WalletFlow.Api.BackgroundTasks;

// Tâche de fond : toutes les 15 minutes, met à jour les connexions dont la dernière mise à jour en arrière-plan date de 6 heures
// ou plus, soit 4 fois par jour au plus pour chacune (GR Comptes). Elle lit d'abord la liste, puis met à jour quelques connexions
// à la fois, chacune avec son propre accès à la base : une banque lente ne retient pas les autres, et la panne d'une connexion
// n'empêche pas la mise à jour des suivantes.
public class BankBalancesBackgroundService : RecurringBackgroundService
{
    public static readonly TimeSpan PassInterval = TimeSpan.FromMinutes(15);

    // Au plus ce nombre de connexions mises à jour en même temps : assez pour ne pas attendre chaque banque l'une après l'autre,
    // assez peu pour ne prendre qu'une petite part des connexions à la base.
    public const int ConcurrentUpdates = 4;

    private readonly ILogger<BankBalancesBackgroundService> logger;

    // Reçoit de quoi créer un accès à la base pour chaque connexion, les verrous des tâches, l'horloge, le bilan de santé des tâches
    // et le journal technique.
    public BankBalancesBackgroundService(
        IServiceScopeFactory scopeFactory,
        IBackgroundTaskLocks locks,
        TimeProvider clock,
        BackgroundTaskHealth health,
        ILogger<BankBalancesBackgroundService> logger)
        : base(scopeFactory, locks, clock, PassInterval, health)
    {
        this.logger = logger;
    }

    // Fait un passage. Une panne ne doit pas arrêter l'API : la tâche réessaiera au prochain passage. Le journal désigne une
    // connexion par son identifiant, jamais par la banque ni par l'utilisateur (SS §7).
    public override async Task RunPassAsync(CancellationToken cancellationToken = default)
    {
        List<Guid> connectionIds;

        try
        {
            connectionIds = await RunInScopeAsync<BankBackgroundUpdateService, List<Guid>>(
                backgroundUpdateService => backgroundUpdateService.FindConnectionsToUpdateAsync(cancellationToken),
                cancellationToken);
        }
        catch (Exception exception) when (!ShutdownCancellation.IsShutdown(exception, cancellationToken))
        {
            logger.LogError(exception, "La liste des connexions bancaires à mettre à jour ne peut pas être lue.");
            return;
        }

        if (connectionIds.Count == 0)
        {
            ReportIdlePass();
            return;
        }

        var updatedCount = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = ConcurrentUpdates, CancellationToken = cancellationToken };

        await Parallel.ForEachAsync(connectionIds, options, async (connectionId, _) =>
        {
            if (await TryUpdateAsync(connectionId, cancellationToken))
            {
                Interlocked.Increment(ref updatedCount);
            }
        });

        logger.LogInformation("{NombreDeConnexions} connexion(s) bancaire(s) mise(s) à jour en arrière-plan.", updatedCount);
    }

    // Met à jour une connexion si son heure est venue. Sa panne va au journal technique et fait échouer le passage, sans arrêter
    // les autres connexions. Renvoie vrai si la mise à jour a eu lieu.
    private async Task<bool> TryUpdateAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        try
        {
            return await RunInScopeAsync<BankBackgroundUpdateService, bool>(
                backgroundUpdateService => backgroundUpdateService.TryUpdateAsync(connectionId, cancellationToken),
                cancellationToken);
        }
        catch (Exception exception) when (!ShutdownCancellation.IsShutdown(exception, cancellationToken))
        {
            logger.LogError(exception, "La mise à jour en arrière-plan de la connexion bancaire {IdentifiantConnexion} a échoué.", connectionId);
            return false;
        }
    }
}
