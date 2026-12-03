using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.BackgroundTasks;

// Tâche de fond : remet chaque jour la base et Keycloak d'accord (voir KeycloakReconciliationService) : adresses recopiées (D9),
// inscriptions abandonnées et profils sans compte effacés (GR Auth).
public class KeycloakReconciliationBackgroundService : RecurringBackgroundService
{
    public static readonly TimeSpan ReconciliationInterval = TimeSpan.FromDays(1);

    private readonly ILogger<KeycloakReconciliationBackgroundService> logger;

    // Reçoit de quoi créer un accès à la base pour chaque passage, les verrous des tâches, l'horloge, le bilan de santé des tâches
    // et le journal technique.
    public KeycloakReconciliationBackgroundService(
        IServiceScopeFactory scopeFactory,
        IBackgroundTaskLocks locks,
        TimeProvider clock,
        BackgroundTaskHealth health,
        ILogger<KeycloakReconciliationBackgroundService> logger)
        : base(scopeFactory, locks, clock, ReconciliationInterval, health)
    {
        this.logger = logger;
    }

    // Fait un passage. Une panne ne doit pas arrêter l'API : la tâche réessaiera au prochain passage.
    public override async Task RunPassAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await RunInScopeAsync<KeycloakReconciliationService, KeycloakReconciliationResult>(
                reconciliation => reconciliation.ReconcileAsync(cancellationToken),
                cancellationToken);

            logger.LogInformation(
                "Passage de nuit avec Keycloak : {NombreDAdresses} adresse(s) recopiée(s), {NombreDInscriptions} inscription(s) abandonnée(s) effacée(s), {NombreDeProfils} profil(s) sans compte effacé(s).",
                result.CopiedEmails,
                result.DeletedSignups,
                result.ErasedProfiles);

            // Le journal ne garde que l'identifiant Keycloak, jamais l'adresse refusée.
            foreach (var subject in result.RefusedEmails)
            {
                logger.LogWarning("L'adresse du compte Keycloak {SujetKeycloak} est refusée par les règles de l'API : son profil garde l'ancienne copie.", subject);
            }

            if (result.OrphansLeft > 0)
            {
                logger.LogError(
                    "{NombreDeProfils} profils n'ont plus de compte chez Keycloak : plus de {Plafond}, aucun n'est effacé. Vérifier que l'API lit le bon realm.",
                    result.OrphansLeft,
                    KeycloakReconciliationService.MaximumOrphansPerPass);
            }
        }
        catch (KeycloakUnavailableException exception)
        {
            logger.LogWarning(exception, "Le passage de nuit avec Keycloak n'a pas fini : Keycloak ne répond pas, ou n'est pas configuré.");
        }
        catch (Exception exception) when (!ShutdownCancellation.IsShutdown(exception, cancellationToken))
        {
            logger.LogError(exception, "Le passage de nuit avec Keycloak a échoué.");
        }
    }
}
