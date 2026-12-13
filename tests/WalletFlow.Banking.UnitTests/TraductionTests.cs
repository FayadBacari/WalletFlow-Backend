using Shouldly;
using WalletFlow.Banking.Application.Cas;
using WalletFlow.Banking.Application.Ports;

namespace WalletFlow.Banking.UnitTests;

// Traduction d'un paiement du fournisseur (RG-SYN-04, ADR 0004).
public sealed class TraductionTests
{
    // Paiement de référence.
    private static TransactionFournisseur Transaction(
        string devise = "EUR",
        string? categorie = "food_and_groceries",
        string? mcc = "5411",
        decimal? montantOrigine = null,
        string? deviseOrigine = null,
        string libelle = "CARREFOUR 12/11",
        string id = "1001") =>
        new(id, false, false, new DateOnly(2026, 12, 1), -12.3456m, devise, libelle, categorie, "m-1", mcc, montantOrigine, deviseOrigine);

    [Fact]
    public void Les_champs_utiles_sont_repris_a_l_identique()
    {
        var paiement = SynchroniserConnexion.Traduire(Transaction())!;
        paiement.Montant.ShouldBe(-12.3456m);
        paiement.Devise.ShouldBe("EUR");
        paiement.CategorieFournisseur.ShouldBe("food_and_groceries");
        paiement.CodeMcc.ShouldBe("5411");
        paiement.IdentifiantMarchand.ShouldBe("m-1");
        paiement.MontantOrigine.ShouldBeNull();
    }

    [Theory]
    [InlineData("54111")]
    [InlineData("54a1")]
    [InlineData("")]
    public void Un_code_mcc_invalide_est_ignore(string mcc) =>
        SynchroniserConnexion.Traduire(Transaction(mcc: mcc))!.CodeMcc.ShouldBeNull();

    [Fact]
    public void Le_montant_d_origine_n_est_garde_que_dans_une_autre_devise_valide()
    {
        SynchroniserConnexion.Traduire(Transaction(montantOrigine: -14.99m, deviseOrigine: "USD"))!.DeviseOrigine.ShouldBe("USD");
        SynchroniserConnexion.Traduire(Transaction(montantOrigine: -12.34m, deviseOrigine: "EUR"))!.MontantOrigine.ShouldBeNull();
        SynchroniserConnexion.Traduire(Transaction(montantOrigine: -14.99m, deviseOrigine: "usd"))!.MontantOrigine.ShouldBeNull();
        SynchroniserConnexion.Traduire(Transaction(montantOrigine: -14.99m, deviseOrigine: null))!.MontantOrigine.ShouldBeNull();
    }

    [Fact]
    public void Une_categorie_absente_ou_non_classee_est_vide() =>
        SynchroniserConnexion.Traduire(Transaction(categorie: "uncategorized"))!.CategorieFournisseur.ShouldBeNull();

    [Fact]
    public void Un_paiement_sans_devise_valide_ou_sans_identifiant_utilisable_est_ecarte()
    {
        SynchroniserConnexion.Traduire(Transaction(devise: "EURO")).ShouldBeNull();
        SynchroniserConnexion.Traduire(Transaction(id: string.Empty)).ShouldBeNull();
        SynchroniserConnexion.Traduire(Transaction(id: new string('1', 65))).ShouldBeNull();
    }

    [Fact]
    public void Le_libelle_est_borne_a_2000_caracteres() =>
        SynchroniserConnexion.Traduire(Transaction(libelle: new string('x', 3000)))!.Libelle.Length.ShouldBe(2000);
}
