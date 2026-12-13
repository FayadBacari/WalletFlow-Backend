using CsCheck;
using Shouldly;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.UnitTests;

// Détection des abonnements (RG-ABO-01 à RG-ABO-03) : intervalles admis, montants proches de la médiane,
// un intrus par suite, et des achats fréquents qui ne deviennent presque jamais un abonnement.
public sealed class DetecteurTests
{
    private static readonly DateOnly Debut = new(2025, 1, 5);

    [Theory]
    [InlineData(Periodicite.Hebdomadaire, 7, 3)]
    [InlineData(Periodicite.Mensuelle, 30, 3)]
    [InlineData(Periodicite.Trimestrielle, 91, 2)]
    [InlineData(Periodicite.Annuelle, 365, 2)]
    public void Une_suite_reguliere_avec_assez_de_paiements_est_un_abonnement(Periodicite attendue, int jours, int nombre)
    {
        var detection = Detecteur.Detecter(Suite(nombre, jours, 9.99m)).ShouldHaveSingleItem();
        detection.Periodicite.ShouldBe(attendue);
        detection.Paiements.Count.ShouldBe(nombre);
        Detecteur.Detecter(Suite(nombre - 1, jours, 9.99m)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(27, true)]
    [InlineData(34, true)]
    [InlineData(26, false)]
    [InlineData(35, false)]
    public void L_intervalle_mensuel_va_de_27_a_34_jours(int jours, bool detecte) =>
        Detecteur.Detecter(Suite(3, jours, 9.99m)).Any(d => d.Periodicite == Periodicite.Mensuelle).ShouldBe(detecte);

    [Fact]
    public void Les_montants_doivent_rester_a_20_pourcent_de_la_mediane()
    {
        Detecteur.Detecter([Debit(0, 10m), Debit(30, 11.9m), Debit(60, 12m)]).ShouldHaveSingleItem();
        Detecteur.Detecter([Debit(0, 10m), Debit(30, 13m), Debit(60, 16m)]).ShouldBeEmpty();
    }

    [Fact]
    public void Une_hausse_progressive_garde_les_paiements_les_plus_recents()
    {
        var paiements = Enumerable.Range(0, 12).Select(i => Debit(30 * i, 8m + (0.5m * i))).ToList();
        var detection = Detecteur.Detecter(paiements).ShouldHaveSingleItem();
        detection.Dernier.ShouldBe(paiements[^1]);
        detection.Paiements.Count.ShouldBeGreaterThanOrEqualTo(3);
        detection.Paiements.Count.ShouldBeLessThan(12);
    }

    [Fact]
    public void Un_seul_paiement_intercale_est_tolere_dans_une_suite()
    {
        var avecDoublon = new List<Debit> { Debit(0, 9.99m), Debit(30, 9.99m), Debit(32, 9.99m), Debit(61, 9.99m) };
        var detection = Detecteur.Detecter(avecDoublon).ShouldHaveSingleItem();
        detection.Periodicite.ShouldBe(Periodicite.Mensuelle);
        detection.Paiements.Count.ShouldBe(3);
        detection.Dernier.Date.ShouldBe(Debut.AddDays(61));

        // Un doublon et un achat dans la même suite : deux intrus, rien n'est détecté.
        Detecteur.Detecter([.. avecDoublon, Debit(45, 10.5m)]).ShouldBeEmpty();
    }

    [Fact]
    public void Des_intrus_anciens_ecartent_seulement_le_debut_de_la_suite()
    {
        var paiements = Suite(12, 30, 13.49m).Concat([Debit(31, 13.49m), Debit(95, 13.49m), Debit(275, 13.49m)]).ToList();
        var detection = Detecteur.Detecter(paiements).ShouldHaveSingleItem();
        detection.Periodicite.ShouldBe(Periodicite.Mensuelle);
        detection.Dernier.Date.ShouldBe(Debut.AddDays(330));
        detection.Paiements[0].Date.ShouldBeGreaterThan(Debut.AddDays(95));
        Detecteur.Intrus([.. paiements.OrderBy(p => p.Date)], detection.Paiements).ShouldBeLessThanOrEqualTo(Detecteur.IntrusTolere);
    }

    [Fact]
    public void Un_cafe_chaque_jour_n_est_pas_un_abonnement()
    {
        var cafes = Enumerable.Range(0, 123).Select(j => Debit(j, 3.5m)).ToList();
        Detecteur.Detecter(cafes).ShouldBeEmpty();
    }

    [Fact]
    public void Des_courses_tous_les_trois_ou_quatre_jours_ne_donnent_presque_jamais_d_abonnement()
    {
        // Avant la règle de l'intrus, chaque historique en donnait une douzaine. Il en reste quand plusieurs
        // courses de montants voisins tombent par hasard à une semaine d'écart, sans autre course voisine entre.
        var detections = new List<int>();
        for (var graine = 0; graine < 200; graine++)
        {
            var aleatoire = new Random(graine);
            var courses = new List<Debit>();
            for (var jour = 0; jour < 180; jour += aleatoire.Next(3, 5))
            {
                courses.Add(Debit(jour, Math.Round(18m + (77m * (decimal)aleatoire.NextDouble()), 2)));
            }

            detections.Add(Detecteur.Detecter(courses).Count);
        }

        detections.Average().ShouldBeLessThan(0.5);
        detections.Max().ShouldBeLessThanOrEqualTo(3);
    }

    [Fact]
    public void Un_cafe_presque_chaque_jour_pendant_un_an_ne_donne_presque_jamais_d_abonnement()
    {
        var total = 0;
        for (var graine = 0; graine < 100; graine++)
        {
            var aleatoire = new Random(graine);
            var cafes = Enumerable.Range(0, 365).Where(_ => aleatoire.NextDouble() < 0.7).Select(j => Debit(j, Math.Round(3m + (decimal)aleatoire.NextDouble(), 2))).ToList();
            total += Detecteur.Detecter(cafes).Count;
        }

        total.ShouldBeLessThanOrEqualTo(10);
    }

    [Fact]
    public void Deux_abonnements_du_meme_marchand_sont_separes_par_le_montant()
    {
        var apple = Suite(3, 30, 0.99m).Concat(Suite(3, 30, 9.99m, decalage: 3)).ToList();
        Detecteur.Detecter(apple).Select(d => d.Dernier.Montant).ShouldBe([0.99m, 9.99m], ignoreOrder: true);
    }

    [Fact]
    public void Deux_abonnements_au_meme_prix_chez_le_meme_marchand_ne_se_distinguent_pas_d_achats_frequents()
    {
        // Chaque suite a les paiements de l'autre pour intrus : comme un achat fréquent, rien n'est détecté.
        var deuxComptes = Suite(4, 30, 13.49m).Concat(Suite(4, 30, 13.49m, decalage: 15)).ToList();
        Detecteur.Detecter(deuxComptes).ShouldBeEmpty();
    }

    [Fact]
    public void Deux_abonnements_du_meme_marchand_a_deux_jours_d_ecart_sont_separes_par_le_montant()
    {
        var petit = Suite(4, 30, 5m).ToList();
        var grand = Suite(4, 30, 50m, decalage: 2).ToList();
        var detections = Detecteur.Detecter(petit.Concat(grand));
        detections.Count.ShouldBe(2);
        detections.Select(d => d.Paiements.Select(p => p.IdPaiement).Order().ToList())
            .ShouldBe([petit.Select(p => p.IdPaiement).Order().ToList(), grand.Select(p => p.IdPaiement).Order().ToList()], ignoreOrder: true);
    }

    [Fact]
    public void Des_achats_ponctuels_ne_sont_pas_un_abonnement() =>
        Detecteur.Detecter([Debit(0, 35m), Debit(12, 18m), Debit(80, 42m), Debit(200, 35m)]).ShouldBeEmpty();

    [Fact]
    public void Toute_suite_reguliere_generee_est_detectee_avec_sa_periodicite()
    {
        var periodicite = Gen.Int[0, 3].Select(i => Periodicites.Toutes[i]);
        Gen.Select(periodicite, Gen.Int[0, 6], Gen.Int[100, 50000], Gen.Int[0, 1000000]).Sample((p, extra, centimes, graine) =>
        {
            var (min, max, requis) = Periodicites.Regle(p);
            var aleatoire = new Random(graine);
            var date = Debut;
            var baseMontant = centimes / 100m;
            var paiements = new List<Debit>();
            for (var i = 0; i < requis + extra; i++)
            {
                paiements.Add(new Debit(Guid.CreateVersion7(), date, Math.Round(baseMontant * (0.92m + (0.16m * (decimal)aleatoire.NextDouble())), 2)));
                date = date.AddDays(aleatoire.Next(min, max + 1));
            }

            var detection = Detecteur.Detecter(paiements).ShouldHaveSingleItem();
            detection.Periodicite.ShouldBe(p);
            detection.Paiements.Count.ShouldBe(paiements.Count);
        });
    }

    [Fact]
    public void Une_detection_ne_reprend_jamais_deux_fois_un_paiement_et_respecte_ses_regles()
    {
        var debit = Gen.Select(Gen.Int[0, 800], Gen.Int[1, 3000]).Select((jour, centimes) => new Debit(Guid.CreateVersion7(), Debut.AddDays(jour), centimes / 100m));
        debit.List[0, 40].Sample(debits =>
        {
            var detections = Detecteur.Detecter(debits);
            detections.SelectMany(d => d.Paiements).Select(p => p.IdPaiement).ShouldBeUnique();
            foreach (var detection in detections)
            {
                var (min, max, requis) = Periodicites.Regle(detection.Periodicite);
                detection.Paiements.Count.ShouldBeGreaterThanOrEqualTo(requis);
                detection.Paiements.Zip(detection.Paiements.Skip(1), (a, b) => b.Date.DayNumber - a.Date.DayNumber).ShouldAllBe(e => e >= min && e <= max);
                var montants = detection.Paiements.Select(p => p.Montant).Order().ToList();
                var mediane = montants.Count % 2 == 1 ? montants[montants.Count / 2] : (montants[(montants.Count / 2) - 1] + montants[montants.Count / 2]) / 2;
                montants.ShouldAllBe(m => Math.Abs(m - mediane) <= mediane * 0.2m);
                var groupe = Detecteur.Grouper(debits).Single(g => g.Contains(detection.Dernier)).OrderBy(d => d.Date).ToList();
                Detecteur.Intrus(groupe, detection.Paiements).ShouldBeLessThanOrEqualTo(Detecteur.IntrusTolere);
            }

            Detecteur.Grouper(debits).Count.ShouldBeGreaterThanOrEqualTo(detections.Count);
        });
    }

    [Fact]
    public void Des_abonnements_entremeles_du_meme_marchand_sont_tous_retrouves_separement()
    {
        var abonnement = Gen.Select(Gen.Int[0, 12], Gen.Int[3, 8], Gen.Int[0, 1000000]);
        Gen.Select(abonnement.Array[2, 4], Gen.Int[100, 2000]).Sample((abonnements, centimes) =>
        {
            var attendus = new List<List<Debit>>();
            for (var n = 0; n < abonnements.Length; n++)
            {
                var (decalage, nombre, graine) = abonnements[n];
                var aleatoire = new Random(graine);
                var montant = centimes / 100m * (decimal)Math.Pow(3, n);
                var date = Debut.AddDays(decalage);
                var suite = new List<Debit>();
                for (var i = 0; i < nombre; i++)
                {
                    suite.Add(new Debit(Guid.CreateVersion7(), date, montant));
                    date = date.AddDays(aleatoire.Next(27, 35));
                }

                attendus.Add(suite);
            }

            var detections = Detecteur.Detecter(attendus.SelectMany(a => a));
            detections.Select(d => string.Join(',', d.Paiements.Select(p => p.IdPaiement).Order()))
                .ShouldBe(attendus.Select(a => string.Join(',', a.Select(p => p.IdPaiement).Order())), ignoreOrder: true);
        });
    }

    // Suite de paiements à intervalle fixe.
    private static IEnumerable<Debit> Suite(int nombre, int jours, decimal montant, int decalage = 0) =>
        Enumerable.Range(0, nombre).Select(i => Debit(decalage + (jours * i), montant));

    // Débit à un nombre de jours du début.
    private static Debit Debit(int jours, decimal montant) => new(Guid.CreateVersion7(), Debut.AddDays(jours), montant);
}
