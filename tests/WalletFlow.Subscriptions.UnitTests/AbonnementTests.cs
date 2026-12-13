using Shouldly;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.UnitTests;

// Vie d'un abonnement (RG-ABO-04 à RG-ABO-07) : détecté à confirmer, débits rattachés, terminé puis repris,
// décisions et nom donnés par l'utilisateur.
public sealed class AbonnementTests
{
    private static readonly DateOnly Dernier = new(2026, 11, 3);
    private static readonly DateTimeOffset Maintenant = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Un_abonnement_detecte_est_a_confirmer_avec_son_prochain_paiement()
    {
        var abonnement = Mensuel(12.99m);
        (abonnement.Decision, abonnement.Activite, abonnement.AlertesPrix).ShouldBe((Decision.AConfirmer, Activite.Actif, true));
        (abonnement.MontantActuel, abonnement.DernierPaiementLe, abonnement.ProchainPaiementLe).ShouldBe((12.99m, Dernier, new DateOnly(2026, 12, 3)));
        abonnement.Nom.ShouldBe("NETFLIX.COM");
    }

    [Theory]
    [InlineData(27, 30, true)]
    [InlineData(34, 100, true)]
    [InlineData(10, 13.5, true)]
    [InlineData(10, 15.6, true)]
    [InlineData(10, 15.61, false)]
    [InlineData(35, 15.61, false)]
    [InlineData(-20, 13, true)]
    public void Un_debit_se_rattache_dans_l_intervalle_ou_avec_un_montant_proche(int jours, double montant, bool accepte) =>
        Mensuel(13m).Accepte(new Debit(Guid.CreateVersion7(), Dernier.AddDays(jours), (decimal)montant)).ShouldBe(accepte);

    [Fact]
    public void Seul_le_debit_le_plus_recent_change_le_montant_actuel()
    {
        var abonnement = Mensuel(13m);
        abonnement.Rattacher(new Debit(Guid.CreateVersion7(), Dernier.AddDays(-40), 11m), DatesParis.Jour(Maintenant));
        abonnement.MontantActuel.ShouldBe(13m);
        abonnement.Rattacher(new Debit(Guid.CreateVersion7(), Dernier.AddDays(30), 15.99m), DatesParis.Jour(Maintenant));
        (abonnement.MontantActuel, abonnement.DernierPaiementLe, abonnement.ProchainPaiementLe).ShouldBe((15.99m, Dernier.AddDays(30), Dernier.AddDays(30).AddMonths(1)));
    }

    [Fact]
    public void Sans_paiement_depuis_plus_de_deux_periodes_l_abonnement_est_termine_puis_revit()
    {
        var abonnement = Mensuel(13m);
        abonnement.MettreAJourActivite(Dernier.AddMonths(2)).ShouldBeFalse();
        abonnement.Activite.ShouldBe(Activite.Actif);
        abonnement.MettreAJourActivite(Dernier.AddMonths(2).AddDays(1)).ShouldBeTrue();
        abonnement.Activite.ShouldBe(Activite.Termine);
        abonnement.Surveille.ShouldBeFalse();
        abonnement.Rattacher(new Debit(Guid.CreateVersion7(), Dernier.AddMonths(3), 13m), Dernier.AddMonths(3));
        abonnement.Activite.ShouldBe(Activite.Actif);
    }

    [Fact]
    public void L_utilisateur_renomme_decide_et_coupe_les_alertes_de_prix()
    {
        var abonnement = Mensuel(13m);
        abonnement.Modifier("  Netflix   famille ", Decision.Ignore, alertesPrix: false);
        (abonnement.Nom, abonnement.Decision, abonnement.AlertesPrix, abonnement.Surveille).ShouldBe(("Netflix famille", Decision.Ignore, false, false));
        Should.Throw<ArgumentException>(() => abonnement.Modifier("   ", Decision.Confirme, true));
        Abonnement.NormaliserNom(new string('a', 150))!.Length.ShouldBe(100);
        Abonnement.NormaliserNom("a\u0007b").ShouldBeNull();
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("NET\u0007FLIX")]
    public void Un_marchand_sans_nom_affichable_ne_donne_pas_sa_cle_comme_nom(string nomMarchand) =>
        Mensuel(13m, nomMarchand).Nom.ShouldBe(Abonnement.NomParDefaut);

    [Fact]
    public void Un_nom_coupe_ne_separe_jamais_un_emoji()
    {
        Abonnement.NormaliserNom(new string('a', 99) + "\U0001F3AC" + "b").ShouldBe(new string('a', 99));
        Abonnement.NormaliserNom(new string('a', 98) + "\U0001F3AC" + "b").ShouldBe(new string('a', 98) + "\U0001F3AC");
    }

    // Abonnement mensuel détecté sur trois paiements, le dernier au montant donné.
    internal static Abonnement Mensuel(decimal montant, string nomMarchand = "NETFLIX.COM")
    {
        var paiements = new[] { Dernier.AddMonths(-2), Dernier.AddMonths(-1), Dernier }
            .Select(d => new Debit(Guid.CreateVersion7(), d, montant))
            .ToList();
        return Abonnement.Detecter(
            Guid.CreateVersion7(),
            new IdUtilisateur(Guid.CreateVersion7()),
            "lib:NETFLIX COM",
            nomMarchand,
            Devise.Euro,
            new Detection(Periodicite.Mensuelle, paiements),
            DatesParis.Jour(Maintenant),
            Maintenant);
    }
}
