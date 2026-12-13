using Shouldly;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Users.Domain;

namespace WalletFlow.Users.UnitTests;

// Règles du profil : création, visites, CGU, suppression (RG-USR-05, RG-USR-06, RG-RGPD-02, RG-RGPD-04).
public sealed class UtilisateurTests
{
    private static readonly DateTimeOffset Maintenant = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    // Profil valide créé à l'instant de référence.
    private static Utilisateur Nouveau() =>
        Utilisateur.Creer(new IdUtilisateur(Guid.CreateVersion7()), "sub-1", "a@exemple.fr", Maintenant).Valeur;

    [Fact]
    public void Creation_active_les_alertes_email_et_exige_les_cgu()
    {
        var utilisateur = Nouveau();
        utilisateur.AlertesEmail.ShouldBeTrue();
        utilisateur.DoitAccepterCgu("2026-12").ShouldBeTrue();
        utilisateur.SuppressionDemandee.ShouldBeFalse();
        utilisateur.DerniereConnexionLe.ShouldBe(Maintenant);
    }

    [Theory]
    [InlineData("", "a@exemple.fr", "jeton-invalide")]
    [InlineData("   ", "a@exemple.fr", "jeton-invalide")]
    [InlineData("sub", "", "email-invalide")]
    [InlineData("sub", "@exemple.fr", "email-invalide")]
    [InlineData("sub", "ab", "email-invalide")]
    [InlineData("sub", "sans-arobase", "email-invalide")]
    public void Creation_refusee_si_le_jeton_est_incomplet(string sub, string email, string code)
    {
        var resultat = Utilisateur.Creer(new IdUtilisateur(Guid.CreateVersion7()), sub, email, Maintenant);
        resultat.EstSucces.ShouldBeFalse();
        resultat.Erreur!.Code.ShouldBe(code);
    }

    [Fact]
    public void Creation_refusee_au_dela_des_limites_de_la_base()
    {
        Utilisateur.Creer(new IdUtilisateur(Guid.CreateVersion7()), new string('s', 256), "a@exemple.fr", Maintenant).EstSucces.ShouldBeFalse();
        Utilisateur.Creer(new IdUtilisateur(Guid.CreateVersion7()), new string('s', 255), "a@exemple.fr", Maintenant).EstSucces.ShouldBeTrue();
        Utilisateur.EmailValide(new string('a', 310) + "@exemple.f").ShouldBeTrue();
        Utilisateur.EmailValide(new string('a', 311) + "@exemple.fr").ShouldBeFalse();
    }

    [Fact]
    public void Une_visite_rapprochee_ne_reecrit_pas_le_profil()
    {
        var utilisateur = Nouveau();
        utilisateur.EnregistrerVisite("a@exemple.fr", Maintenant.AddMinutes(59)).ShouldBeFalse();
        utilisateur.DerniereConnexionLe.ShouldBe(Maintenant);
        utilisateur.EnregistrerVisite("a@exemple.fr", Maintenant.AddHours(1)).ShouldBeTrue();
        utilisateur.DerniereConnexionLe.ShouldBe(Maintenant.AddHours(1));
    }

    [Fact]
    public void Une_visite_recopie_la_nouvelle_adresse_mais_ignore_une_adresse_invalide()
    {
        var utilisateur = Nouveau();
        utilisateur.EnregistrerVisite("b@exemple.fr", Maintenant.AddMinutes(1)).ShouldBeTrue();
        utilisateur.Email.ShouldBe("b@exemple.fr");
        utilisateur.EnregistrerVisite(string.Empty, Maintenant.AddMinutes(2)).ShouldBeFalse();
        utilisateur.Email.ShouldBe("b@exemple.fr");
    }

    [Fact]
    public void Seule_la_version_en_vigueur_des_cgu_peut_etre_acceptee()
    {
        var utilisateur = Nouveau();
        utilisateur.AccepterCgu("2025-01", "2026-12", Maintenant).Erreur!.Code.ShouldBe("version-cgu-perimee");
        utilisateur.DoitAccepterCgu("2026-12").ShouldBeTrue();
        utilisateur.AccepterCgu("2026-12", "2026-12", Maintenant).EstSucces.ShouldBeTrue();
        utilisateur.DoitAccepterCgu("2026-12").ShouldBeFalse();
        utilisateur.DoitAccepterCgu("2027-03").ShouldBeTrue();
        utilisateur.CguAccepteesLe.ShouldBe(Maintenant);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-300, true)]
    [InlineData(-301, false)]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public void La_suppression_exige_une_authentification_de_moins_de_cinq_minutes(int decalageSecondes, bool acceptee)
    {
        var utilisateur = Nouveau();
        var resultat = utilisateur.DemanderSuppression(Maintenant.AddSeconds(decalageSecondes), Maintenant);
        resultat.EstSucces.ShouldBe(acceptee);
        utilisateur.SuppressionDemandee.ShouldBe(acceptee);
    }

    [Fact]
    public void Une_seconde_demande_de_suppression_garde_la_premiere_date()
    {
        var utilisateur = Nouveau();
        utilisateur.DemanderSuppression(Maintenant, Maintenant).EstSucces.ShouldBeTrue();
        utilisateur.DemanderSuppression(Maintenant.AddMinutes(2), Maintenant.AddMinutes(2)).EstSucces.ShouldBeTrue();
        utilisateur.SuppressionDemandeeLe.ShouldBe(Maintenant);
    }
}
