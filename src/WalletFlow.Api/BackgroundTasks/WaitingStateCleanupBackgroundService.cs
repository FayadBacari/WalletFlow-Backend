using WalletFlow.Application.Security;

namespace WalletFlow.Api.BackgroundTasks;

// Tâche de fond : efface toutes les heures ce qui attendait en base et n'a plus cours, et les vieux essais des limites de débit
// (voir WaitingStateCleanupService).
public class WaitingStateCleanupBackgroundService : RecurringBackgroundService
{
    public static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    private readonly ILogger<WaitingStateCleanupBackgroundService> logger;

    // Reçoit de quoi créer un accès à la base pour chaque passage, les verrous des tâches, l'horloge, le bilan de santé des tâches
    // et le journal technique.
    public WaitingStateCleanupBackgroundService(
        IServiceScopeFactory scopeFactory,
        IBackgroundTaskLocks locks,
        TimeProvider clock,
        BackgroundTaskHealth health,
        ILogger<WaitingStateCleanupBackgroundService> logger)
        : base(scopeFactory, locks, clock, CleanupInterval, health)
    {
        this.logger = logger;
    }

    // Fait un passage. Une panne ne doit pas arrêter l'API : la tâche réessaiera au prochain passage.
    public override async Task RunPassAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var deletedCount = await RunInScopeAsync<WaitingStateCleanupService, int>(
                cleanupService => cleanupService.DeleteExpiredAsync(cancellationToken),
                cancellationToken);
            logger.LogInformation("{NombreDeLignes} attente(s) expirée(s) ou essai(s) ancien(s) effacé(s).", deletedCount);
        }
        catch (Exception exception) when (!ShutdownCancellation.IsShutdown(exception, cancellationToken))
        {
            logger.LogError(exception, "L'effacement des attentes expirées a échoué.");
        }
    }
}
