using CsCheck;
using Shouldly;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Notifications.Application.Cas;
using WalletFlow.Notifications.Domain;

namespace WalletFlow.Notifications.UnitTests;

// Alertes et e-mails (RG-ALE-01, RG-ALE-02, RG-ALE-05 à RG-ALE-08) : un événement, une alerte ; lecture ;
// noms nettoyés ; e-mails sans montant, avec une date en toutes lettres.
public sealed class AlerteTests
{
    private static readonly DateTimeOffset Maintenant = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly IdUtilisateur Utilisateur = new(Guid.CreateVersion7());

    [Fact]
    public void Un_doublon_range_le_plus_ancien_d_abord_et_sa_cle_ne_depend_pas_de_l_ordre()
    {
        var ancien = new Debit(Guid.CreateVersion7(), new DateOnly(2026, 11, 3), 13.49m);
        var recent = new Debit(Guid.CreateVersion7(), new DateOnly(2026, 11, 5), 13.99m);
        var a = Alerte.Doublon(Guid.CreateVersion7(), Utilisateur, Guid.CreateVersion7(), "Netflix", recent, ancien, Devise.Euro, Maintenant);
        var b = Alerte.Doublon(Guid.CreateVersion7(), Utilisateur, Guid.CreateVersion7(), "Netflix", ancien, recent, Devise.Euro, Maintenant);
        (a.DatePrecedente, a.MontantPrecedent, a.DateEvenement, a.Montant).ShouldBe((ancien.Date, 13.49m, recent.Date, 13.99m));
        a.CleEvenement.ShouldBe(b.CleEvenement);
        a.CleEvenement.ShouldStartWith("doublon:");
    }

    [Fact]
    public void Une_hausse_a_pour_evenement_son_paiement_et_doit_augmenter_le_montant()
    {
        var nouveau = new Debit(Guid.CreateVersion7(), new DateOnly(2026, 11, 3), 15.99m);
        var hausse = Alerte.Hausse(Guid.CreateVersion7(), Utilisateur, Guid.CreateVersion7(), "Netflix", 13.49m, nouveau, Devise.Euro, Maintenant);
        (hausse.Type, hausse.CleEvenement, hausse.DatePrecedente).ShouldBe((TypeAlerte.HaussePrix, $"hausse:{nouveau.IdPaiement:N}", null));
        Should.Throw<ArgumentException>(() => Alerte.Hausse(Guid.CreateVersion7(), Utilisateur, Guid.CreateVersion7(), "Netflix", 15.99m, nouveau, Devise.Euro, Maintenant));
    }

    [Fact]
    public void Une_alerte_de_connexion_a_pour_evenement_sa_connexion_son_type_et_sa_date()
    {
        var idConnexion = Guid.CreateVersion7();
        var jour = new DateOnly(2026, 12, 8);
        var cles = new[] { TypeAlerte.ConsentementBientotExpire, TypeAlerte.ConsentementExpire, TypeAlerte.ConnexionEnErreur }
            .Select(t => Alerte.Connexion(Guid.CreateVersion7(), Utilisateur, t, idConnexion, "Revolut", jour, Maintenant).CleEvenement)
            .ToList();
        cles.ShouldBeUnique();
        cles.ShouldAllBe(c => c.EndsWith($"{idConnexion:N}:2026-12-08", StringComparison.Ordinal));
        Alerte.Connexion(Guid.CreateVersion7(), Utilisateur, TypeAlerte.ConnexionEnErreur, idConnexion, "Revolut", jour.AddDays(1), Maintenant).CleEvenement.ShouldNotBe(cles[2]);
        Should.Throw<ArgumentOutOfRangeException>(() => Alerte.Connexion(Guid.CreateVersion7(), Utilisateur, TypeAlerte.Doublon, idConnexion, "Revolut", jour, Maintenant));
    }

    [Fact]
    public void Lire_une_alerte_garde_la_premiere_lecture_jamais_avant_sa_creation()
    {
        var alerte = Alerte.Connexion(Guid.CreateVersion7(), Utilisateur, TypeAlerte.ConsentementExpire, Guid.CreateVersion7(), "Revolut", new DateOnly(2026, 12, 1), Maintenant);
        alerte.MarquerLue(Maintenant.AddMinutes(-5));
        alerte.LueLe.ShouldBe(Maintenant);
        alerte.MarquerLue(Maintenant.AddDays(1));
        alerte.LueLe.ShouldBe(Maintenant);
    }

    [Theory]
    [InlineData(null, "Banque")]
    [InlineData("  \u0000\u0007 ", "Banque")]
    [InlineData(" Crédit\tAgricole\r\n Sud ", "Crédit Agricole Sud")]
    public void Un_nom_est_nettoye_ou_remplace(string? nom, string attendu) => Alerte.Nom(nom, "Banque").ShouldBe(attendu);

    [Fact]
    public void Tout_nom_nettoye_est_enregistrable()
    {
        Gen.String[Gen.Char, 0, 400].Sample(nom =>
        {
            var propre = Alerte.Nom(nom, "Banque");
            propre.Length.ShouldBeInRange(1, Alerte.LongueurNomMax);
            propre.ShouldNotContain('\0');
            propre.Any(char.IsControl).ShouldBeFalse();
            Should.NotThrow(() => new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetBytes(propre));

            propre.ShouldBe(propre.Trim());
        });
    }

    [Fact]
    public void Aucun_email_ne_contient_de_montant()
    {
        var nouveau = new Debit(Guid.CreateVersion7(), new DateOnly(2026, 11, 3), 15.99m);
        var alertes = new[]
        {
            Alerte.Hausse(Guid.CreateVersion7(), Utilisateur, Guid.CreateVersion7(), "Netflix", 13.49m, nouveau, Devise.Euro, Maintenant),
            Alerte.Doublon(Guid.CreateVersion7(), Utilisateur, Guid.CreateVersion7(), "Netflix", nouveau, nouveau with { IdPaiement = Guid.CreateVersion7() }, Devise.Euro, Maintenant),
            Alerte.Connexion(Guid.CreateVersion7(), Utilisateur, TypeAlerte.ConnexionEnErreur, Guid.CreateVersion7(), "Revolut", new DateOnly(2026, 12, 1), Maintenant),
        };
        foreach (var email in alertes.Select(a => GabaritsEmails.Alerte("a@exemple.fr", a)))
        {
            email.Destinataire.ShouldBe("a@exemple.fr");
            email.Corps.ShouldNotContain("15");
            email.Corps.ShouldNotContain("13");
            email.Corps.ShouldNotContain("€");
            email.Sujet.ShouldStartWith("WalletFlow : ");
        }
    }

    [Fact]
    public void L_email_d_un_acces_bientot_expire_donne_la_date_en_toutes_lettres()
    {
        var alerte = Alerte.Connexion(Guid.CreateVersion7(), Utilisateur, TypeAlerte.ConsentementBientotExpire, Guid.CreateVersion7(), "Revolut", new DateOnly(2026, 12, 18), Maintenant);
        var email = GabaritsEmails.Alerte("a@exemple.fr", alerte);
        email.Corps.ShouldContain("« Revolut » expire le 18 décembre 2026");
        email.Corps.ShouldNotContain("7 jours");
    }

    [Fact]
    public void L_avertissement_d_inactivite_ne_suppose_pas_le_genre_du_lecteur()
    {
        var email = GabaritsEmails.Inactivite("a@exemple.fr", new DateOnly(2027, 1, 10));
        email.Corps.ShouldContain("n'a pas été utilisé depuis près de deux ans");
        email.Corps.ShouldContain("le 10 janvier 2027");
        email.Corps.ShouldNotContain("connecté ");
        email.Corps.ShouldNotContain("connectée");
    }
}
