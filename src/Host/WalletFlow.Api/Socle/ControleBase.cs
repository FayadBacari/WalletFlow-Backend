using System.Globalization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;

namespace WalletFlow.Api.Socle;

// Contrôle de santé : la base répond avec le rôle de l'application, et son schéma a reçu au moins la dernière
// migration que ce code attend. Une API déployée avant la migration ne se dit donc pas prête.
public sealed class ControleBase(SourceDonneesApi source) : IHealthCheck
{
    // Numéro de la dernière migration attendue ; un test le compare aux scripts de l'outil de migration.
    public const int VersionSchema = 3;

    // Lit le numéro de la dernière migration appliquée.
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var commande = source.Source.CreateCommand("SELECT coalesce(max(numero), 0) FROM migration.journal");
            var version = Convert.ToInt32(await commande.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            return version >= VersionSchema
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Schéma de la base en retard sur l'application.");
        }
#pragma warning disable CA1031 // Toute panne de la base rend le service « pas prêt », sans détail exposé.
        catch (Exception)
#pragma warning restore CA1031
        {
            return HealthCheckResult.Unhealthy("Base indisponible.");
        }
    }
}
