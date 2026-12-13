using Shouldly;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.UnitTests;

// Vie d'un paiement (RG-SYN-06, RG-SYN-07, RG-CLA-02) : une attente suit la banque, un paiement comptabilisé
// ne change plus, une règle n'écrase jamais le choix de l'utilisateur.
public sealed class PaiementTests
{
    private static readonly DateOnly Jour = new(2026, 11, 10);
    private static readonly Guid Loisirs = Guid.CreateVersion7();
    private static readonly Guid Courses = Guid.CreateVersion7();

    [Fact]
    public void Une_attente_reprend_les_donnees_de_la_banque_et_garde_sa_categorie()
    {
        var attente = Fabrique.Paiement(-40m, Jour, enAttente: true, categorie: Courses);
        attente.Choisir(Loisirs, Fabrique.Maintenant);
        var plusTard = Fabrique.Maintenant.AddHours(2);

        attente.MettreAJour(Fabrique.Donnees(-42m, Jour.AddDays(1), "CB CARREFOUR CITY", enAttente: false), plusTard).ShouldBeTrue();
        (attente.Montant, attente.DateOperation, attente.Statut, attente.NomMarchand).ShouldBe((-42m, Jour.AddDays(1), StatutPaiement.Comptabilise, "CARREFOUR CITY"));
        (attente.IdCategorie, attente.SourceCategorie, attente.ModifieLe).ShouldBe((Loisirs, SourceCategorie.Manuelle, plusTard));
    }

    [Fact]
    public void Un_paiement_comptabilise_ne_change_plus_et_une_mise_a_jour_sans_changement_ne_touche_pas_la_date()
    {
        var comptabilise = Fabrique.Paiement(-40m, Jour);
        comptabilise.MettreAJour(Fabrique.Donnees(-1m, Jour, enAttente: true), Fabrique.Maintenant.AddDays(1)).ShouldBeFalse();
        comptabilise.Montant.ShouldBe(-40m);

        var attente = Fabrique.Paiement(-40m, Jour, enAttente: true);
        attente.MettreAJour(Fabrique.Donnees(-40m, Jour, enAttente: true), Fabrique.Maintenant.AddDays(1)).ShouldBeFalse();
        attente.ModifieLe.ShouldBe(Fabrique.Maintenant);
    }

    [Fact]
    public void Une_regle_n_ecrase_jamais_un_choix_de_l_utilisateur()
    {
        var paiement = Fabrique.Paiement(-10m, Jour, categorie: Courses);
        paiement.Reclasser(Loisirs, SourceCategorie.Regle, Fabrique.Maintenant).ShouldBeTrue();
        paiement.Reclasser(Loisirs, SourceCategorie.Regle, Fabrique.Maintenant).ShouldBeFalse();
        paiement.Choisir(Courses, Fabrique.Maintenant);
        paiement.Reclasser(Loisirs, SourceCategorie.Regle, Fabrique.Maintenant).ShouldBeFalse();
        (paiement.IdCategorie, paiement.ChoixManuel).ShouldBe((Courses, true));
        paiement.AnnulerChoix(Loisirs, SourceCategorie.Regle, Fabrique.Maintenant);
        (paiement.IdCategorie, paiement.SourceCategorie).ShouldBe((Loisirs, SourceCategorie.Regle));
        Should.Throw<ArgumentOutOfRangeException>(() => paiement.AnnulerChoix(Courses, SourceCategorie.Manuelle, Fabrique.Maintenant));
    }

    [Fact]
    public void Le_remplacant_herite_seulement_d_un_choix_de_l_utilisateur()
    {
        var attenteChoisie = Fabrique.Paiement(-40m, Jour, enAttente: true, categorie: Courses);
        attenteChoisie.Choisir(Loisirs, Fabrique.Maintenant);
        var remplacant = Fabrique.Paiement(-41m, Jour, categorie: Courses);
        remplacant.HeriterChoix(attenteChoisie, Fabrique.Maintenant);
        (remplacant.IdCategorie, remplacant.SourceCategorie).ShouldBe((Loisirs, SourceCategorie.Manuelle));

        var attenteParDefaut = Fabrique.Paiement(-40m, Jour, enAttente: true, categorie: Loisirs);
        var autre = Fabrique.Paiement(-41m, Jour, categorie: Courses);
        autre.HeriterChoix(attenteParDefaut, Fabrique.Maintenant);
        (autre.IdCategorie, autre.SourceCategorie).ShouldBe((Courses, SourceCategorie.Defaut));
    }

    [Fact]
    public void La_date_de_modification_ne_precede_jamais_l_import()
    {
        var paiement = Fabrique.Paiement(-10m, Jour, enAttente: true);
        paiement.Choisir(Loisirs, Fabrique.Maintenant.AddMinutes(-5));
        paiement.ModifieLe.ShouldBe(paiement.ImporteLe);
        paiement.MettreAJour(Fabrique.Donnees(-11m, Jour, enAttente: true), Fabrique.Maintenant.AddMinutes(-5)).ShouldBeTrue();
        paiement.ModifieLe.ShouldBe(paiement.ImporteLe);
    }
}
