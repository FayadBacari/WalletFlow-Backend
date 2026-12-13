using WalletFlow.Banking.Application.Ports;
using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Banking.Application.Cas;

// Suppression du compte (RG-RGPD-02) : d'abord le client chez le fournisseur, qui emporte connexions et
// consentements, puis les données du module. Reprise sans risque : un client déjà supprimé est ignoré.
public sealed class SuppressionBanking(IDepotBanking depot, IUniteDeTravailBanking unite, IFournisseurBancaire fournisseur)
    : ISuppressionDonneesUtilisateur
{
    public int Ordre => 10;

    // Supprime le client chez le fournisseur, puis connexions, comptes et client ici.
    public async Task SupprimerAsync(CancellationToken annulation)
    {
        var client = await depot.LireClientAsync(annulation);
        if (client is not null)
        {
            await fournisseur.SupprimerClientAsync(client.IdentifiantFournisseur, annulation);
        }

        foreach (var connexion in await depot.LireConnexionsAsync(annulation))
        {
            depot.SupprimerConnexion(connexion);
        }

        await unite.ValiderAsync(annulation);
        await depot.SupprimerClientAsync(annulation);
        await unite.ValiderAsync(annulation);
    }
}

// Export des connexions et des comptes (RG-RGPD-01), sans les identifiants techniques du fournisseur.
public sealed class ExportBanking(GestionConnexions connexions) : IExportDonneesUtilisateur
{
    public string Section => "connexions";

    // Connexions et comptes de l'utilisateur.
    public async Task<object> ExporterAsync(CancellationToken annulation) => await connexions.ListerAsync(annulation);
}
