using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Socle;

// Planificateur sur la vraie base : une seule instance exécute une échéance ; une exécution interrompue ou en
// échec est reprise à la fin du bail ; la date suivante n'est écrite qu'après le succès.
public sealed class PlanificationTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deux_instances_n_executent_une_echeance_qu_une_fois()
    {
        var tache = await TacheAsync();
        var horloge = new HorlogeReglable(DateTimeOffset.UtcNow);
        var resultats = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Planificateur(tache, horloge).TenterAsync(tache, _annulation)));

        resultats.Count(r => r).ShouldBe(1);
        tache.Executions.ShouldBe(1);
        (await ProchaineAsync(tache)).ShouldBe(tache.Prochaine, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Une_execution_interrompue_est_reprise_a_la_fin_du_bail()
    {
        var tache = await TacheAsync();
        var horloge = new HorlogeReglable(DateTimeOffset.UtcNow);
        using (var arret = CancellationTokenSource.CreateLinkedTokenSource(_annulation))
        {
            tache.Arret = arret;
            await Should.ThrowAsync<OperationCanceledException>(() => Planificateur(tache, horloge).TenterAsync(tache, arret.Token));
        }

        (await ProchaineAsync(tache)).ShouldBe(horloge.GetUtcNow() + PlanificateurTaches.Bail, TimeSpan.FromMilliseconds(1));

        tache.Arret = null;
        horloge.Avancer(PlanificateurTaches.Bail - TimeSpan.FromMinutes(1));
        (await Planificateur(tache, horloge).TenterAsync(tache, _annulation)).ShouldBeFalse();

        horloge.Avancer(TimeSpan.FromMinutes(2));
        (await Planificateur(tache, horloge).TenterAsync(tache, _annulation)).ShouldBeTrue();
        tache.Executions.ShouldBe(2);
        (await ProchaineAsync(tache)).ShouldBe(tache.Prochaine, TimeSpan.FromMilliseconds(1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Une_execution_en_echec_est_reprise_a_la_fin_du_bail(bool delaiDepasse)
    {
        var tache = await TacheAsync();
        var horloge = new HorlogeReglable(DateTimeOffset.UtcNow);
        tache.Panne = delaiDepasse ? new TaskCanceledException("délai dépassé") : new InvalidOperationException("panne simulée");
        (await Planificateur(tache, horloge).TenterAsync(tache, _annulation)).ShouldBeFalse();

        tache.Panne = null;
        horloge.Avancer(PlanificateurTaches.Bail + TimeSpan.FromSeconds(1));
        (await Planificateur(tache, horloge).TenterAsync(tache, _annulation)).ShouldBeTrue();
        tache.Executions.ShouldBe(2);
    }

    [Theory]
    [InlineData("2027-03-27T12:00:00Z", "2027-03-28T01:30:00Z")]
    [InlineData("2027-03-28T01:00:00Z", "2027-03-28T01:30:00Z")]
    [InlineData("2027-03-28T01:30:00Z", "2027-03-29T01:30:00Z")]
    [InlineData("2026-10-24T12:00:00Z", "2026-10-25T02:30:00Z")]
    [InlineData("2026-10-25T00:30:00Z", "2026-10-25T02:30:00Z")]
    [InlineData("2026-12-13T02:30:00Z", "2026-12-14T02:30:00Z")]
    public void L_heure_de_Paris_est_tenue_aux_changements_d_heure(string maintenant, string attendue) =>
        Calendrier.ProchaineHeureParis(DateTimeOffset.Parse(maintenant, System.Globalization.CultureInfo.InvariantCulture), new TimeOnly(3, 30))
            .ShouldBe(DateTimeOffset.Parse(attendue, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void La_prochaine_execution_suit_toujours_maintenant_d_un_jour_au_plus_et_tombe_a_l_heure_dite()
    {
        var paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
        foreach (var heure in new[] { new TimeOnly(3, 30), new TimeOnly(4, 30), new TimeOnly(5, 0), new TimeOnly(6, 0) })
        {
            for (var maintenant = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); maintenant.Year < 2028; maintenant = maintenant.AddMinutes(30))
            {
                var prochaine = Calendrier.ProchaineHeureParis(maintenant, heure);
                prochaine.ShouldBeGreaterThan(maintenant);
                (prochaine - maintenant).ShouldBeLessThanOrEqualTo(TimeSpan.FromHours(25));
                TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(prochaine, paris).DateTime).ShouldBe(heure);
            }
        }
    }

    // Tâche d'essai inscrite dans la table, échue depuis une minute.
    private async Task<TacheEssai> TacheAsync()
    {
        var nom = "essai." + string.Concat(Guid.NewGuid().ToString("N").Select(c => (char)('a' + (c % 26))));
        await environnement.ExecuterAsync(
            "INSERT INTO commun.tache_planifiee (nom, prochaine_execution_le) VALUES ($1, now() - interval '1 minute')", nom);
        return new TacheEssai(nom);
    }

    // Prochaine exécution enregistrée.
    private async Task<DateTimeOffset> ProchaineAsync(TacheEssai tache) =>
        new(await environnement.ValeurAsync<DateTime>("SELECT prochaine_execution_le FROM commun.tache_planifiee WHERE nom = $1", tache.Nom), TimeSpan.Zero);

    // Une instance du planificateur, avec le rôle système de l'API.
    private PlanificateurTaches Planificateur(TacheEssai tache, TimeProvider horloge) => new(
        [tache],
        environnement.Api.Services.GetRequiredService<SourceDonneesSysteme>(),
        horloge,
        Options.Create(new OptionsPlanification()),
        NullLogger<PlanificateurTaches>.Instance);

    // Tâche qui compte ses exécutions ; elle peut échouer, ou être interrompue par l'arrêt de l'instance.
    private sealed class TacheEssai(string nom) : ITachePlanifiee
    {
        private int _executions;

        public string Nom => nom;

        public int Executions => _executions;

        public Exception? Panne { get; set; }

        public CancellationTokenSource? Arret { get; set; }

        public DateTimeOffset Prochaine { get; } = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddDays(2);

        // Toujours la même date, pour la retrouver dans la table.
        public DateTimeOffset ProchaineExecution(DateTimeOffset maintenant) => Prochaine;

        // Compte l'exécution, puis échoue ou s'interrompt si demandé.
        public async Task ExecuterAsync(CancellationToken annulation)
        {
            Interlocked.Increment(ref _executions);
            if (Arret is not null)
            {
                await Arret.CancelAsync();
                annulation.ThrowIfCancellationRequested();
            }

            if (Panne is not null)
            {
                throw Panne;
            }
        }
    }

    // Horloge que le test avance.
    private sealed class HorlogeReglable(DateTimeOffset depart) : TimeProvider
    {
        private DateTimeOffset _maintenant = depart;

        // Avance l'horloge.
        public void Avancer(TimeSpan duree) => _maintenant += duree;

        // Heure courante.
        public override DateTimeOffset GetUtcNow() => _maintenant;
    }
}
