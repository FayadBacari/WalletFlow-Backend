using Shouldly;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.UnitTests;

// Surveillance d'un abonnement (RG-ALE-01, RG-ALE-02, RG-ALE-04) : prélèvement en double, hausse de prix,
// alertes de prix coupées par l'utilisateur, historique des montants.
public sealed class SurveillanceTests
{
    private static readonly DateOnly Aujourdhui = new(2026, 11, 20);

    [Theory]
    [InlineData(14, true)]
    [InlineData(15, false)]
    [InlineData(0, true)]
    public void Deux_debits_a_moins_d_une_demi_periode_sont_un_doublon(int ecart, bool doublon)
    {
        var abonnement = AbonnementTests.Mensuel(13m);
        var precedent = Debit(Aujourdhui.AddDays(-ecart - 1), 13m);
        var nouveau = Debit(Aujourdhui.AddDays(-1), 13m);
        var anomalie = Surveillance.Examiner(abonnement, nouveau, [precedent], Aujourdhui);
        (anomalie?.EstDoublon ?? false).ShouldBe(doublon);
    }

    [Fact]
    public void Un_doublon_range_toujours_le_plus_ancien_en_premier()
    {
        var abonnement = AbonnementTests.Mensuel(13m);
        var plusRecent = Debit(Aujourdhui.AddDays(-2), 13m);
        var anomalie = Surveillance.Examiner(abonnement, Debit(Aujourdhui.AddDays(-5), 13m), [plusRecent], Aujourdhui)!;
        anomalie.Nouveau.ShouldBe(plusRecent);
        anomalie.Precedent.Date.ShouldBeLessThanOrEqualTo(anomalie.Nouveau.Date);
    }

    [Theory]
    [InlineData(10, 10.5, true)]
    [InlineData(10, 10.49, false)]
    [InlineData(100, 103, true)]
    [InlineData(100, 102.99, false)]
    [InlineData(5, 5.4, false)]
    [InlineData(13, 12, false)]
    public void Une_hausse_compte_si_elle_atteint_3_pourcent_et_50_centimes(double avant, double apres, bool hausse)
    {
        var abonnement = AbonnementTests.Mensuel((decimal)avant);
        var anomalie = Surveillance.Examiner(abonnement, Debit(Aujourdhui.AddDays(-1), (decimal)apres), [Debit(Aujourdhui.AddDays(-31), (decimal)avant)], Aujourdhui);
        (anomalie is { EstDoublon: false }).ShouldBe(hausse);
    }

    [Fact]
    public void Les_alertes_de_prix_coupees_et_les_debits_anciens_ne_produisent_pas_de_hausse()
    {
        var abonnement = AbonnementTests.Mensuel(10m);
        var precedent = Debit(Aujourdhui.AddDays(-40), 10m);
        Surveillance.Examiner(abonnement, Debit(Aujourdhui.AddDays(-30), 20m), [precedent], Aujourdhui).ShouldBeNull();
        Surveillance.Examiner(abonnement, Debit(Aujourdhui.AddDays(-29), 20m), [precedent], Aujourdhui).ShouldNotBeNull();
        abonnement.Modifier(abonnement.Nom, Decision.Confirme, alertesPrix: false);
        Surveillance.Examiner(abonnement, Debit(Aujourdhui.AddDays(-1), 20m), [precedent], Aujourdhui).ShouldBeNull();
        Surveillance.Examiner(abonnement, Debit(Aujourdhui.AddDays(-1), 10m), [Debit(Aujourdhui.AddDays(-3), 10m)], Aujourdhui)!.EstDoublon.ShouldBeTrue();
    }

    [Fact]
    public void Un_debit_arrive_en_retard_se_compare_au_debit_qui_le_precede_dans_le_temps()
    {
        var abonnement = AbonnementTests.Mensuel(12m);
        var autres = new[] { Debit(Aujourdhui.AddDays(-50), 10m), Debit(Aujourdhui.AddDays(-5), 12m) };
        var anomalie = Surveillance.Examiner(abonnement, Debit(Aujourdhui.AddDays(-20), 12m), autres, Aujourdhui).ShouldNotBeNull();
        (anomalie.EstDoublon, anomalie.Precedent.Montant).ShouldBe((false, 10m));
    }

    [Fact]
    public void L_historique_garde_le_premier_montant_puis_chaque_changement()
    {
        var debits = new[] { (0, 10m), (30, 10m), (60, 12m), (90, 12m), (120, 11m) }
            .Select(x => Debit(Aujourdhui.AddDays(x.Item1 - 200), x.Item2));
        Surveillance.Historique(debits).Select(d => d.Montant).ShouldBe([10m, 12m, 11m]);
    }

    // Débit à une date.
    private static Debit Debit(DateOnly date, decimal montant) => new(Guid.CreateVersion7(), date, montant);
}
