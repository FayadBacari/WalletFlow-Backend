using WalletFlow.BuildingBlocks.Infrastructure.Configuration;

namespace WalletFlow.Api.Socle;

// En-tête Host accepté : hors développement, la liste des noms publics de l'API doit être explicite. Le joker
// « * » laisserait passer n'importe quel nom d'hôte, repris ensuite dans les adresses générées.
public static class HotesAutorises
{
    // Refuse le démarrage si AllowedHosts est vide ou contient le joker.
    public static void Verifier(IConfiguration configuration, IHostEnvironment environnement)
    {
        if (!ConfigurationExigee.Exigee(environnement))
        {
            return;
        }

        var hotes = (configuration["AllowedHosts"] ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hotes.Length == 0 || hotes.Contains("*", StringComparer.Ordinal))
        {
            throw new InvalidOperationException("AllowedHosts doit lister les noms publics de l'API hors développement (pas de « * »).");
        }
    }
}
