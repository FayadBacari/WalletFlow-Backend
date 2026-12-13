using Shouldly;
using WalletFlow.Banking.Domain;

namespace WalletFlow.Banking.UnitTests;

// Cycle de vie d'une connexion (RG-CNX-06 à RG-CNX-08, RG-SYN-03, RG-SYN-08, RG-ALE-05).
public sealed class ConnexionTests
{
    private static readonly DateTimeOffset Maintenant = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);

    // Connexion active dont le consentement finit dans 180 jours.
    private static Connexion Nouvelle() =>
        Connexion.Creer(Guid.CreateVersion7(), new(Guid.CreateVersion7()), "c1", "revolut_fr", "Revolut", Maintenant.AddDays(180), Maintenant);

    [Fact]
    public void Une_connexion_nait_active()
    {
        var connexion = Nouvelle();
        connexion.Etat.ShouldBe(EtatConnexion.Active);
        connexion.PremierImportFiniLe.ShouldBeNull();
    }

    [Fact]
    public void Trois_jours_d_echecs_consecutifs_font_passer_en_erreur_une_seule_fois()
    {
        var connexion = Nouvelle();
        connexion.EnregistrerEchec(Maintenant).ShouldBeFalse();
        connexion.EnregistrerEchec(Maintenant.AddDays(3).AddSeconds(-1)).ShouldBeFalse();
        connexion.Etat.ShouldBe(EtatConnexion.Active);
        connexion.EnregistrerEchec(Maintenant.AddDays(3)).ShouldBeTrue();
        connexion.Etat.ShouldBe(EtatConnexion.EnErreur);
        connexion.EnregistrerEchec(Maintenant.AddDays(4)).ShouldBeFalse();
    }

    [Fact]
    public void Une_synchronisation_reussie_efface_les_echecs_et_sort_de_l_erreur()
    {
        var connexion = Nouvelle();
        connexion.EnregistrerEchec(Maintenant);
        connexion.EnregistrerSynchro(Maintenant.AddDays(2));
        connexion.EchecsDepuis.ShouldBeNull();
        connexion.EnregistrerEchec(Maintenant.AddDays(4)).ShouldBeFalse();

        connexion.EnregistrerEchec(Maintenant.AddDays(7)).ShouldBeTrue();
        connexion.EnregistrerSynchro(Maintenant.AddDays(8));
        connexion.Etat.ShouldBe(EtatConnexion.Active);
    }

    [Fact]
    public void Un_consentement_expire_ne_compte_plus_d_echecs_et_ne_revient_que_par_un_renouvellement()
    {
        var connexion = Nouvelle();
        connexion.ExpirerConsentement().ShouldBeTrue();
        connexion.ExpirerConsentement().ShouldBeFalse();
        connexion.EnregistrerEchec(Maintenant.AddDays(10)).ShouldBeFalse();
        connexion.EnregistrerSynchro(Maintenant.AddDays(10));
        connexion.Etat.ShouldBe(EtatConnexion.ConsentementExpire);
        connexion.PeutActualiser(Maintenant).ShouldBeFalse();

        connexion.Renouveler(Maintenant.AddDays(200)).ShouldBeTrue();
        connexion.Etat.ShouldBe(EtatConnexion.Active);
        connexion.FinConsentement.ShouldBe(Maintenant.AddDays(200));
    }

    [Fact]
    public void Un_nouveau_consentement_rend_active_une_connexion_en_erreur_et_oublie_ses_echecs()
    {
        var connexion = Nouvelle();
        connexion.EnregistrerEchec(Maintenant);
        connexion.EnregistrerEchec(Maintenant.AddDays(3));
        connexion.Etat.ShouldBe(EtatConnexion.EnErreur);
        connexion.Renouveler(Maintenant.AddDays(200)).ShouldBeTrue();
        connexion.Etat.ShouldBe(EtatConnexion.Active);
        connexion.EnregistrerEchec(Maintenant.AddDays(4)).ShouldBeFalse();
        connexion.Etat.ShouldBe(EtatConnexion.Active);
    }

    [Fact]
    public void Relire_le_meme_consentement_d_une_connexion_en_erreur_ne_la_renouvelle_pas()
    {
        var connexion = Nouvelle();
        connexion.EnregistrerEchec(Maintenant);
        connexion.EnregistrerEchec(Maintenant.AddDays(3));
        connexion.Renouveler(Maintenant.AddDays(180)).ShouldBeFalse();
        connexion.Renouveler(Maintenant.AddDays(170)).ShouldBeFalse();
        connexion.Etat.ShouldBe(EtatConnexion.EnErreur);
        Nouvelle().Renouveler(Maintenant.AddDays(180)).ShouldBeFalse();
    }

    [Fact]
    public void Une_fin_de_consentement_relue_plus_precise_que_la_base_n_est_pas_un_renouvellement()
    {
        var connexion = Nouvelle();
        connexion.EnregistrerEchec(Maintenant);
        connexion.Renouveler(Maintenant.AddDays(180).AddTicks(7)).ShouldBeFalse();
        connexion.EchecsDepuis.ShouldBe(Maintenant);

        connexion.Renouveler(Maintenant.AddDays(180).AddTicks(7).AddSeconds(1)).ShouldBeTrue();
        connexion.EchecsDepuis.ShouldBeNull();
    }

    [Fact]
    public void Une_tentative_de_doublon_est_signalee_une_heure()
    {
        var connexion = Nouvelle();
        connexion.DoublonRecent(Maintenant).ShouldBeFalse();
        connexion.SignalerTentativeDoublon(Maintenant);
        connexion.DoublonRecent(Maintenant).ShouldBeTrue();
        connexion.DoublonRecent(Maintenant.AddMinutes(59)).ShouldBeTrue();
        connexion.DoublonRecent(Maintenant.AddHours(1)).ShouldBeFalse();
        connexion.DoublonRecent(Maintenant.AddMinutes(-1)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(7, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void Le_preavis_commence_sept_jours_avant_la_fin_du_consentement(int joursRestants, bool attendu)
    {
        var connexion = Connexion.Creer(Guid.CreateVersion7(), new(Guid.CreateVersion7()), "c1", "b", "B", Maintenant.AddDays(joursRestants), Maintenant);
        connexion.ConsentementBientotFini(Maintenant).ShouldBe(attendu);
    }

    [Fact]
    public void L_actualisation_attend_la_date_permise_par_la_banque()
    {
        var connexion = Nouvelle();
        connexion.PeutActualiser(Maintenant).ShouldBeTrue();
        connexion.FixerActualisationPossible(Maintenant.AddMinutes(30));
        connexion.PeutActualiser(Maintenant.AddMinutes(29)).ShouldBeFalse();
        connexion.PeutActualiser(Maintenant.AddMinutes(30)).ShouldBeTrue();
    }

    [Fact]
    public void Le_premier_import_ne_se_termine_qu_une_fois()
    {
        var connexion = Nouvelle();
        connexion.TerminerPremierImport(Maintenant);
        connexion.TerminerPremierImport(Maintenant.AddDays(1));
        connexion.PremierImportFiniLe.ShouldBe(Maintenant);
    }

    [Fact]
    public void Les_textes_de_la_banque_sont_bornes_aux_limites_de_la_base()
    {
        var connexion = Connexion.Creer(Guid.CreateVersion7(), new(Guid.CreateVersion7()), "c1", new string('c', 150), "  ", Maintenant, Maintenant);
        connexion.CodeBanque.Length.ShouldBe(100);
        connexion.NomBanque.Length.ShouldBe(100);
    }

    [Fact]
    public void Un_nom_de_banque_garde_ses_emojis_entiers_et_perd_ses_caracteres_de_controle()
    {
        var connexion = Connexion.Creer(Guid.CreateVersion7(), new(Guid.CreateVersion7()), "c1", "b", new string('n', 199) + "\U0001F3E6" + "x", Maintenant, Maintenant);
        connexion.NomBanque.ShouldBe(new string('n', 199));
        Connexion.Creer(Guid.CreateVersion7(), new(Guid.CreateVersion7()), "c1", "b", "Ban\0que\u0007", Maintenant, Maintenant).NomBanque.ShouldBe("Ban que");
    }
}
