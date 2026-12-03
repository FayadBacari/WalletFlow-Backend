using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.BackgroundTasks;

// Tâche de fond : toutes les 5 minutes, prévient chaque utilisateur qui vient de se connecter avec un code de secours (GR
// Notifications). Chaque passage relit les connexions depuis le début du dernier passage réussi, moins une minute pour un
// événement enregistré en retard, sans remonter plus de 7 jours ; le premier passage relit les 7 derniers jours, pour rattraper
// un arrêt de l'API. Keycloak garde ses événements un an. Une connexion déjà signalée ne l'est jamais deux fois (voir
// BackupCodeAlertService), et l'e-mail donne le moment de la connexion, même signalée en retard.
public class BackupCodeAlertsBackgroundService : RecurringBackgroundService
{
    public static readonly TimeSpan AlertInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaximumLookback = TimeSpan.FromDays(7);
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(1);

    private readonly TimeProvider clock;
    private readonly ILogger<BackupCodeAlertsBackgroundService> logger;
    private DateTime? lastSucceededPassStart;

    // Reçoit de quoi créer un accès à la base pour chaque passage, les verrous des tâches, l'horloge, le bilan de santé des tâches
    // et le journal technique.
    public BackupCodeAlertsBackgroundService(
        IServiceScopeFactory scopeFactory,
        IBackgroundTaskLocks locks,
        TimeProvider clock,
        BackgroundTaskHealth health,
        ILogger<BackupCodeAlertsBackgroundService> logger)
        : base(scopeFactory, locks, clock, AlertInterval, health)
    {
        this.clock = clock;
        this.logger = logger;
    }

    // Fait un passage. Une panne ne doit pas arrêter l'API : le passage suivant relit depuis le même moment.
    public override async Task RunPassAsync(CancellationToken cancellationToken = default)
    {
        var passStart = clock.GetUtcNow().UtcDateTime;
        var oldest = passStart - MaximumLookback;
        var since = lastSucceededPassStart is DateTime previousStart && previousStart - Overlap > oldest ? previousStart - Overlap : oldest;

        try
        {
            var alertCount = await RunInScopeAsync<BackupCodeAlertService, int>(
                alerts => alerts.SendAlertsAsync(since, cancellationToken),
                cancellationToken);

            lastSucceededPassStart = passStart;
            logger.LogInformation("{NombreDAlertes} alerte(s) de code de secours préparée(s).", alertCount);
        }
        catch (KeycloakUnavailableException exception)
        {
            logger.LogWarning(exception, "Les connexions par code de secours n'ont pas été lues : Keycloak ne répond pas, ou n'est pas configuré.");
        }
        catch (Exception exception) when (!ShutdownCancellation.IsShutdown(exception, cancellationToken))
        {
            logger.LogError(exception, "Les alertes de code de secours ont échoué.");
        }
    }
}
