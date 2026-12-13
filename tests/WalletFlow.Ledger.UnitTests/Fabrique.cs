using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.UnitTests;

// Paiements de test.
internal static class Fabrique
{
    public static readonly DateTimeOffset Maintenant = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
    public static readonly Guid Compte = Guid.CreateVersion7();
    public static readonly IdUtilisateur Utilisateur = new(Guid.CreateVersion7());

    // Paiement importé.
    public static Paiement Paiement(
        decimal montant,
        DateOnly date,
        string libelle = "CARTE X1234 CARREFOUR",
        bool enAttente = false,
        string devise = "EUR",
        Guid? compte = null,
        DateTimeOffset? importeLe = null,
        Guid? categorie = null,
        SourceCategorie source = SourceCategorie.Defaut) =>
        Domain.Paiement.Importer(
            Guid.CreateVersion7(),
            compte ?? Compte,
            Utilisateur,
            Donnees(montant, date, libelle, enAttente, devise),
            categorie ?? Guid.CreateVersion7(),
            source,
            importeLe ?? Maintenant);

    // Données bancaires d'un paiement.
    public static DonneesBancaires Donnees(decimal montant, DateOnly date, string libelle = "CARTE X1234 CARREFOUR", bool enAttente = false, string devise = "EUR", string? id = null) =>
        new(id ?? Guid.NewGuid().ToString("N"), date, montant, Devise.Depuis(devise), libelle, null, null, null, "food_and_groceries", null, enAttente);
}
