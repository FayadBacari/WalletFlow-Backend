using Microsoft.Extensions.Time.Testing;
using Shouldly;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Users.Application.Cas;
using WalletFlow.Users.Application.Ports;
using WalletFlow.Users.Contracts;

namespace WalletFlow.Users.UnitTests;

// RG-RGPD-04 : prévenir à 23 mois, supprimer à 24 mois après au moins 30 jours de préavis, relancer
// les suppressions demandées qui n'ont pas abouti depuis un jour.
public sealed class InactiviteTests
{
    private static readonly DateTimeOffset Maintenant = new(2026, 12, 11, 3, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Les_limites_passees_au_registre_suivent_la_regle()
    {
        var registre = new RegistreFactice();
        var traitement = new TraiterInactivite(registre, new PublicateurFactice(), new FakeTimeProvider(Maintenant));

        await traitement.ExecuterAsync(CancellationToken.None);

        registre.LimitePreavis.ShouldBe(Maintenant.AddMonths(-24).AddDays(30));
        registre.LimiteSuppression.ShouldBe(Maintenant.AddMonths(-24));
        registre.PrevenusAvant.ShouldBe(Maintenant.AddDays(-30));
        registre.EnSouffranceAvant.ShouldBe(Maintenant.AddDays(-1));
    }

    [Fact]
    public async Task L_avertissement_part_avant_la_marque_et_annonce_la_date_de_suppression()
    {
        var a = Guid.CreateVersion7();
        var publicateur = new PublicateurFactice();
        var registre = new RegistreFactice { APrevenir = [a], Journal = publicateur.Journal };
        var traitement = new TraiterInactivite(registre, publicateur, new FakeTimeProvider(Maintenant));

        var bilan = await traitement.ExecuterAsync(CancellationToken.None);

        bilan.Messages.ShouldBe(1);
        publicateur.Journal.ShouldBe([$"publie InactiviteSignalee {a}", $"marque {a}"]);
        publicateur.Messages.OfType<InactiviteSignalee>().Single().SuppressionLe.ShouldBe(new DateOnly(2027, 1, 10));
    }

    [Fact]
    public async Task Chaque_compte_a_supprimer_n_est_demande_qu_une_fois()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var publicateur = new PublicateurFactice();
        var registre = new RegistreFactice { ASupprimer = [a, b], EnSouffrance = [b] };
        var traitement = new TraiterInactivite(registre, publicateur, new FakeTimeProvider(Maintenant));

        var bilan = await traitement.ExecuterAsync(CancellationToken.None);

        bilan.Messages.ShouldBe(2);
        publicateur.Messages.OfType<SuppressionCompteDemandee>().Select(m => m.IdUtilisateur).ShouldBe([a, b], ignoreOrder: true);
    }

    [Fact]
    public async Task La_marque_de_suppression_est_posee_par_le_registre_avant_le_message()
    {
        var a = Guid.CreateVersion7();
        var publicateur = new PublicateurFactice();
        var registre = new RegistreFactice { ASupprimer = [a], Journal = publicateur.Journal };
        var traitement = new TraiterInactivite(registre, publicateur, new FakeTimeProvider(Maintenant));

        var bilan = await traitement.ExecuterAsync(CancellationToken.None);

        publicateur.Journal.ShouldBe([$"suppression {a}", $"publie SuppressionCompteDemandee {a}"]);
        bilan.SuppressionsDemandees.ShouldBe([a]);
    }

    [Fact]
    public async Task Un_compte_deja_marque_entre_la_lecture_et_la_marque_n_est_pas_demande_deux_fois()
    {
        var a = Guid.CreateVersion7();
        var publicateur = new PublicateurFactice();
        var registre = new RegistreFactice { ASupprimer = [a], DejaMarques = [a] };
        var traitement = new TraiterInactivite(registre, publicateur, new FakeTimeProvider(Maintenant));

        var bilan = await traitement.ExecuterAsync(CancellationToken.None);

        bilan.Messages.ShouldBe(0);
        bilan.SuppressionsDemandees.ShouldBeEmpty();
        publicateur.Messages.ShouldBeEmpty();
    }

    // Registre en mémoire qui retient les limites reçues.
    private sealed class RegistreFactice : IRegistreUtilisateurs
    {
        public IReadOnlyList<Guid> APrevenir { get; init; } = [];

        public IReadOnlyList<Guid> ASupprimer { get; init; } = [];

        public IReadOnlyList<Guid> EnSouffrance { get; init; } = [];

        public IReadOnlyList<Guid> DejaMarques { get; init; } = [];

        public List<string> Journal { get; init; } = [];

        public DateTimeOffset LimitePreavis { get; private set; }

        public DateTimeOffset LimiteSuppression { get; private set; }

        public DateTimeOffset PrevenusAvant { get; private set; }

        public DateTimeOffset EnSouffranceAvant { get; private set; }

        public Task<IReadOnlyList<Guid>> LireAPrevenirAsync(DateTimeOffset limite, CancellationToken annulation)
        {
            LimitePreavis = limite;
            return Task.FromResult(APrevenir);
        }

        public Task MarquerPrevenuAsync(Guid idUtilisateur, DateTimeOffset maintenant, CancellationToken annulation)
        {
            Journal.Add($"marque {idUtilisateur}");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Guid>> LireASupprimerAsync(DateTimeOffset limite, DateTimeOffset prevenusAvant, CancellationToken annulation)
        {
            LimiteSuppression = limite;
            PrevenusAvant = prevenusAvant;
            return Task.FromResult(ASupprimer);
        }

        public Task<bool> MarquerSuppressionAsync(Guid idUtilisateur, DateTimeOffset maintenant, CancellationToken annulation)
        {
            Journal.Add($"suppression {idUtilisateur}");
            return Task.FromResult(!DejaMarques.Contains(idUtilisateur));
        }

        public Task<IReadOnlyList<Guid>> LireSuppressionsEnSouffranceAsync(DateTimeOffset avant, CancellationToken annulation)
        {
            EnSouffranceAvant = avant;
            return Task.FromResult(EnSouffrance);
        }

        public Task SupprimerProfilAsync(Guid idUtilisateur, CancellationToken annulation) => Task.CompletedTask;
    }

    // Publicateur en mémoire.
    private sealed class PublicateurFactice : IPublicateurMessages
    {
        public List<object> Messages { get; } = [];

        public List<string> Journal { get; } = [];

        public ValueTask PublierAsync<T>(T message)
            where T : class
        {
            Messages.Add(message);
            Journal.Add($"publie {typeof(T).Name} {((IMessageUtilisateur)message).IdUtilisateur}");
            return ValueTask.CompletedTask;
        }
    }
}
