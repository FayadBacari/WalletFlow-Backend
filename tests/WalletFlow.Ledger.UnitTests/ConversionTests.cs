using Shouldly;
using WalletFlow.Banking.Contracts;
using WalletFlow.Ledger.Application.Cas;

namespace WalletFlow.Ledger.UnitTests;

// Paiement reçu de Banking (RG-SYN-04) : valeurs vérifiées et bornées avant l'enregistrement ; seuls les
// débits comptabilisés d'un marchand connu partent à la détection des abonnements (RG-ABO-01).
public sealed class ConversionTests
{
    private static readonly DateOnly Jour = new(2026, 11, 10);

    [Fact]
    public void Un_paiement_de_banking_est_verifie_et_borne()
    {
        var donnees = EnregistrerPaiements.Convertir(Paiement() with { Montant = -12.34565m, Libelle = new string('A', 2500) }, enAttente: false)!;
        donnees.Montant.ShouldBe(-12.3456m);
        donnees.Libelle.Length.ShouldBe(2000);

        EnregistrerPaiements.Convertir(Paiement() with { Devise = "eur" }, false).ShouldBeNull();
        EnregistrerPaiements.Convertir(Paiement() with { Identifiant = new string('1', 65) }, false).ShouldBeNull();
        EnregistrerPaiements.Convertir(Paiement() with { Montant = 1_000_000_000_000_000m }, false).ShouldBeNull();
        EnregistrerPaiements.Convertir(Paiement() with { CodeMcc = "54a1" }, false)!.CodeMcc.ShouldBeNull();
        EnregistrerPaiements.Convertir(Paiement() with { CategorieFournisseur = new string('c', 101) }, false)!.CategorieFournisseur.ShouldBeNull();
        var sansOrigine = EnregistrerPaiements.Convertir(Paiement() with { MontantOrigine = -5m, DeviseOrigine = "XX" }, false)!;
        (sansOrigine.MontantOrigine, sansOrigine.DeviseOrigine).ShouldBe((null, null));
        EnregistrerPaiements.Convertir(Paiement(), enAttente: true)!.EnAttente.ShouldBeTrue();
    }

    [Fact]
    public void Seuls_les_debits_comptabilises_d_un_marchand_connu_vont_a_la_detection_des_abonnements()
    {
        var debit = Fabrique.Paiement(-15.99m, Jour, libelle: "NETFLIX.COM");
        var evenement = EnregistrerPaiements.EnDebit(debit)!;
        (evenement.Montant, evenement.Devise, evenement.CleMarchand).ShouldBe((15.99m, "EUR", "lib:NETFLIX COM"));
        EnregistrerPaiements.EnDebit(Fabrique.Paiement(15.99m, Jour, libelle: "NETFLIX.COM")).ShouldBeNull();
        EnregistrerPaiements.EnDebit(Fabrique.Paiement(-15.99m, Jour, libelle: "NETFLIX.COM", enAttente: true)).ShouldBeNull();
        EnregistrerPaiements.EnDebit(Fabrique.Paiement(-15.99m, Jour, libelle: "12345678")).ShouldBeNull();
    }

    // Paiement de Banking valide.
    private static PaiementBancaire Paiement() => new("tx-1", Jour, -10m, "EUR", "CARTE X1234 CARREFOUR", null, null, null, "food_and_groceries", "5411", EnAttente: false);
}
