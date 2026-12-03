using WalletFlow.Application.Devices;

namespace WalletFlow.Api.BackgroundTasks;

// Tâche de fond : oublie chaque jour les appareils inutilisés depuis un an (MPD §3, SS §3).
public class ForgottenDevicesCleanupBackgroundService : RecurringBackgroundService
{
    public static readonly TimeSpan CleanupInterval = TimeSpan.FromDays(1);

    private readonly ILogger<ForgottenDevicesCleanupBackgroundService> logger;

    // Reçoit de quoi créer un accès à la base pour chaque passage, les verrous des tâches, l'horloge, le bilan de santé des tâches
    // et le journal technique.
    public ForgottenDevicesCleanupBackgroundService(
        IServiceScopeFactory scopeFactory,
        IBackgroundTaskLocks locks,
        TimeProvider clock,
        BackgroundTaskHealth health,
        ILogger<ForgottenDevicesCleanupBackgroundService> logger)
        : base(scopeFactory, locks, clock, CleanupInterval, health)
    {
        this.logger = logger;
    }

    // Fait un passage. Une panne ne doit pas arrêter l'API : la tâche réessaiera au prochain passage.
    public override async Task RunPassAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var forgottenCount = await RunInScopeAsync<ForgottenDevicesCleanupService, int>(
                cleanupService => cleanupService.DeleteForgottenDevicesAsync(cancellationToken),
                cancellationToken);

            logger.LogInformation("{NombreDAppareils} appareil(s) oublié(s).", forgottenCount);
        }
        catch (Exception exception) when (!ShutdownCancellation.IsShutdown(exception, cancellationToken))
        {
            logger.LogError(exception, "L'oubli des appareils inutilisés a échoué.");
        }
    }
}
