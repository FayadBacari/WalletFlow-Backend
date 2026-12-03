using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.UserAccounts;

namespace WalletFlow.Api.BackgroundTasks;

// Tâche de fond : efface chaque jour chez Keycloak les inscriptions non confirmées dont le lien a expiré (GR Auth).
public class UnconfirmedAccountsCleanupBackgroundService : RecurringBackgroundService
{
    public static readonly TimeSpan CleanupInterval = TimeSpan.FromDays(1);

    private readonly ILogger<UnconfirmedAccountsCleanupBackgroundService> logger;

    // Reçoit de quoi créer un accès à la base pour chaque passage, les verrous des tâches, l'horloge, le bilan de santé des tâches
    // et le journal technique.
    public UnconfirmedAccountsCleanupBackgroundService(
        IServiceScopeFactory scopeFactory,
        IBackgroundTaskLocks locks,
        TimeProvider clock,
        BackgroundTaskHealth health,
        ILogger<UnconfirmedAccountsCleanupBackgroundService> logger)
        : base(scopeFactory, locks, clock, CleanupInterval, health)
    {
        this.logger = logger;
    }

    // Fait un passage. Une panne ne doit pas arrêter l'API : la tâche réessaiera au prochain passage.
    public override async Task RunPassAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var deletedCount = await RunInScopeAsync<UnconfirmedAccountsCleanupService, int>(
                cleanupService => cleanupService.DeleteExpiredKeycloakSignupsAsync(cancellationToken),
                cancellationToken);

            logger.LogInformation("{NombreDeComptes} inscription(s) Keycloak non confirmée(s) effacée(s).", deletedCount);
        }
        catch (KeycloakUnavailableException exception)
        {
            logger.LogWarning(exception, "Les inscriptions Keycloak non confirmées n'ont pas été effacées : Keycloak ne répond pas, ou n'est pas configuré.");
        }
        catch (Exception exception) when (!ShutdownCancellation.IsShutdown(exception, cancellationToken))
        {
            logger.LogError(exception, "L'effacement des inscriptions Keycloak non confirmées a échoué.");
        }
    }
}
