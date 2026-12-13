namespace WalletFlow.BuildingBlocks.Application;

// Suppression des données d'un module pour l'utilisateur courant (RG-RGPD-02, RG-RGPD-04).
// Chaque module l'implémente ; l'opération doit pouvoir être rejouée sans effet de bord (reprise).
public interface ISuppressionDonneesUtilisateur
{
    // Ordre de passage : le fournisseur bancaire est révoqué avant tout le reste (§11).
    int Ordre { get; }

    // Supprime toutes les données du module pour l'utilisateur courant.
    Task SupprimerAsync(CancellationToken annulation);
}

// Export des données d'un module pour l'utilisateur courant (RG-RGPD-01).
public interface IExportDonneesUtilisateur
{
    // Nom de la section dans le fichier exporté.
    string Section { get; }

    // Données du module, sérialisables en JSON.
    Task<object> ExporterAsync(CancellationToken annulation);
}
