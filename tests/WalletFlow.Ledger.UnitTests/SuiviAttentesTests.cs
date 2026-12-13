using Shouldly;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.UnitTests;

// Remplacement d'un paiement en attente par le paiement comptabilisé (RG-SYN-06) : critères du remplaçant,
// et seul le choix manuel de l'utilisateur lui est transmis.
public sealed class SuiviAttentesTests
{
    private static readonly DateOnly Jour = new(2026, 11, 10);
    private static readonly HashSet<Guid> Aucun = [];

    [Theory]
    [InlineData(-48, 0, true)]
    [InlineData(-48.01, 0, false)]
    [InlineData(-32, 0, true)]
    [InlineData(-31.99, 0, false)]
    [InlineData(-40, -3, true)]
    [InlineData(-40, -4, false)]
    [InlineData(-40, 10, true)]
    [InlineData(-40, 11, false)]
    [InlineData(40, 0, false)]
    public void Le_remplacant_a_un_montant_proche_une_date_voisine_et_le_meme_sens(double montant, int jours, bool remplace)
    {
        var attente = Fabrique.Paiement(-40m, Jour, enAttente: true);
        var candidat = Fabrique.Paiement((decimal)montant, Jour.AddDays(jours));
        (SuiviAttentes.Remplacant(attente, [candidat], Aucun) is not null).ShouldBe(remplace);
    }

    [Fact]
    public void Un_petit_montant_tolere_un_euro_d_ecart()
    {
        var attente = Fabrique.Paiement(-2m, Jour, enAttente: true);
        SuiviAttentes.Remplacant(attente, [Fabrique.Paiement(-3m, Jour)], Aucun).ShouldNotBeNull();
        SuiviAttentes.Remplacant(attente, [Fabrique.Paiement(-3.01m, Jour)], Aucun).ShouldBeNull();
    }

    [Fact]
    public void Le_remplacant_est_du_meme_compte_de_la_meme_devise_comptabilise_et_importe_apres()
    {
        var attente = Fabrique.Paiement(-40m, Jour, enAttente: true);
        SuiviAttentes.Remplacant(attente, [Fabrique.Paiement(-40m, Jour, compte: Guid.CreateVersion7())], Aucun).ShouldBeNull();
        SuiviAttentes.Remplacant(attente, [Fabrique.Paiement(-40m, Jour, devise: "USD")], Aucun).ShouldBeNull();
        SuiviAttentes.Remplacant(attente, [Fabrique.Paiement(-40m, Jour, enAttente: true)], Aucun).ShouldBeNull();
        SuiviAttentes.Remplacant(attente, [Fabrique.Paiement(-40m, Jour, importeLe: Fabrique.Maintenant.AddDays(-1))], Aucun).ShouldBeNull();
    }

    [Fact]
    public void Le_meme_marchand_puis_le_montant_le_plus_proche_sont_preferes_et_un_remplacant_ne_sert_qu_une_fois()
    {
        var attente = Fabrique.Paiement(-40m, Jour, enAttente: true);
        var autreMarchandExact = Fabrique.Paiement(-40m, Jour, libelle: "UBER");
        var memeMarchand = Fabrique.Paiement(-44m, Jour.AddDays(2));
        var memeMarchandProche = Fabrique.Paiement(-41m, Jour.AddDays(3));
        SuiviAttentes.Remplacant(attente, [autreMarchandExact, memeMarchand, memeMarchandProche], Aucun).ShouldBe(memeMarchandProche);
        SuiviAttentes.Remplacant(attente, [autreMarchandExact, memeMarchand, memeMarchandProche], new HashSet<Guid> { memeMarchandProche.IdPaiement }).ShouldBe(memeMarchand);
        SuiviAttentes.Remplacant(attente, [autreMarchandExact], Aucun).ShouldBe(autreMarchandExact);
    }

    [Fact]
    public void Seul_le_choix_manuel_d_une_attente_est_garde_et_il_passe_au_remplacant()
    {
        var loisirs = Guid.CreateVersion7();
        Should.Throw<ArgumentException>(() => ChoixAttente.Garder(Guid.CreateVersion7(), Fabrique.Paiement(-40m, Jour, enAttente: true), Fabrique.Maintenant));
        var choisie = Fabrique.Paiement(-40m, Jour, enAttente: true);
        choisie.Choisir(loisirs, Fabrique.Maintenant);
        Should.Throw<ArgumentException>(() => ChoixAttente.Garder(Guid.CreateVersion7(), Fabrique.Paiement(-40m, Jour), Fabrique.Maintenant));

        var garde = ChoixAttente.Garder(Guid.CreateVersion7(), choisie, Fabrique.Maintenant);
        var arrive = Fabrique.Paiement(-41m, Jour.AddDays(1), importeLe: Fabrique.Maintenant.AddDays(2));
        SuiviAttentes.Remplacant(garde.Trace(), [arrive], Aucun).ShouldBe(arrive);
        arrive.HeriterChoix(garde, Fabrique.Maintenant.AddDays(2));
        (arrive.IdCategorie, arrive.SourceCategorie).ShouldBe((loisirs, SourceCategorie.Manuelle));
    }
}
