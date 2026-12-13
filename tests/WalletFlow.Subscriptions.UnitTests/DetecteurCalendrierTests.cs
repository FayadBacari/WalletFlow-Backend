using CsCheck;
using Shouldly;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.UnitTests;

// Détecteur face aux cas limites du calendrier cités par le plan (§6.2) : fins de mois, années bissextiles,
// jours ouvrés.
public sealed class DetecteurCalendrierTests
{
    [Fact]
    public void Un_prelevement_le_31_reste_mensuel_malgre_un_fevrier_bissextile()
    {
        var dates = new DateOnly[] { new(2028, 1, 31), new(2028, 2, 29), new(2028, 3, 31), new(2028, 4, 30), new(2028, 5, 31) };

        var detection = Detecteur.Detecter(Debits(dates, 9.99m)).ShouldHaveSingleItem();

        detection.Periodicite.ShouldBe(Periodicite.Mensuelle);
        detection.Paiements.Select(p => p.Date).ShouldBe(dates);
    }

    [Fact]
    public void Un_prelevement_decale_au_lundi_quand_le_1er_tombe_un_week_end_reste_mensuel()
    {
        var dates = new DateOnly[] { new(2026, 2, 2), new(2026, 3, 2), new(2026, 4, 1), new(2026, 5, 1), new(2026, 6, 1) };

        Detecteur.Detecter(Debits(dates, 5.99m)).ShouldHaveSingleItem().Periodicite.ShouldBe(Periodicite.Mensuelle);
    }

    [Fact]
    public void Un_abonnement_annuel_pris_un_29_fevrier_reste_annuel_les_annees_suivantes()
    {
        var dates = new DateOnly[] { new(2028, 2, 29), new(2029, 2, 28), new(2030, 2, 28) };

        var detection = Detecteur.Detecter(Debits(dates, 69m)).ShouldHaveSingleItem();

        detection.Periodicite.ShouldBe(Periodicite.Annuelle);
        detection.Paiements.Count.ShouldBe(3);
    }

    [Fact]
    public void Un_jour_de_facturation_quelconque_ramene_a_la_longueur_du_mois_donne_toujours_un_abonnement_mensuel()
    {
        Gen.Select(Gen.Int[2020, 2035], Gen.Int[1, 12], Gen.Int[1, 31], Gen.Int[3, 14]).Sample((annee, mois, jour, nombre) =>
        {
            var premier = new DateOnly(annee, mois, 1);
            var dates = Enumerable.Range(0, nombre)
                .Select(i => premier.AddMonths(i))
                .Select(m => new DateOnly(m.Year, m.Month, Math.Min(jour, DateTime.DaysInMonth(m.Year, m.Month))))
                .ToList();

            var detection = Detecteur.Detecter(Debits(dates, 12.99m)).ShouldHaveSingleItem();

            detection.Periodicite.ShouldBe(Periodicite.Mensuelle);
            detection.Paiements.Count.ShouldBe(nombre);
        });
    }

    // Débits du même montant aux dates données.
    private static List<Debit> Debits(IEnumerable<DateOnly> dates, decimal montant) =>
        dates.Select(d => new Debit(Guid.CreateVersion7(), d, montant)).ToList();
}
