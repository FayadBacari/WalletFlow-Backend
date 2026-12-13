using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using WalletFlow.BuildingBlocks.Infrastructure.Messagerie;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.IntegrationTests.Infrastructure;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Domain;

namespace WalletFlow.IntegrationTests.Notifications;

// Contrat de l'adaptateur PostgreSQL des alertes, sur la vraie base et sous la RLS.
public sealed class DepotAlertesTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Le_depot_dit_si_l_evenement_est_nouveau_et_n_enregistre_qu_une_alerte_par_evenement()
    {
        var idUtilisateur = Guid.NewGuid();
        var idConnexion = Guid.NewGuid();
        var jour = BanqueSimulee.AujourdhuiParis();
        var executeur = environnement.Api.Services.GetRequiredService<ExecuteurUtilisateur>();
        var nouvelles = new List<bool>();

        foreach (var date in new[] { jour, jour, jour.AddDays(1) })
        {
            await executeur.ExecuterAsync<IServiceProvider>(idUtilisateur, async fournisseur =>
            {
                var alerte = Alerte.Connexion(Guid.NewGuid(), new IdUtilisateur(idUtilisateur), TypeAlerte.ConnexionEnErreur, idConnexion, "Banque", date, DateTimeOffset.UtcNow);
                nouvelles.Add(await fournisseur.GetRequiredService<IDepotNotifications>().AjouterSiNouvelleAsync(alerte, _annulation));
                await fournisseur.GetRequiredService<IUniteDeTravailNotifications>().ValiderAsync(_annulation);
            });
        }

        nouvelles.ShouldBe([true, false, true]);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM notifications.alerte WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(2);
    }
}
