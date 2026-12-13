using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Users.Application.Cas;

// Export de toutes les données de l'utilisateur courant, section par module (RG-RGPD-01).
// Le fichier est produit à la demande et n'est jamais stocké sur le serveur (§11).
public sealed class ExporterDonnees(IEnumerable<IExportDonneesUtilisateur> modules, TimeProvider horloge)
{
    // Données de tous les modules, avec la date de l'export.
    public async Task<IReadOnlyDictionary<string, object>> ExecuterAsync(CancellationToken annulation)
    {
        var export = new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["exporte_le"] = horloge.GetUtcNow(),
        };
        foreach (var module in modules)
        {
            export[module.Section] = await module.ExporterAsync(annulation);
        }

        return export;
    }
}
