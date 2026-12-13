using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Securite;

// Droits RGPD de bout en bout, sur un utilisateur présent dans chaque module (RG-RGPD-01, RG-RGPD-02, RG-RGPD-04).
public sealed class RgpdTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly DonneesUtilisateur _donnees = new(environnement);

    [Fact]
    public async Task L_export_contient_toutes_les_donnees_de_l_utilisateur_et_seulement_les_siennes()
    {
        var a = await _donnees.RemplirAsync();
        var b = await _donnees.RemplirAsync();

        var export = await a.Import.Client.GetFromJsonAsync<JsonElement>("/v1/me/export", _annulation);
        foreach (var section in new[] { "profil", "connexions", "paiements", "categories", "regles", "abonnements", "alertes" })
        {
            export.TryGetProperty(section, out var contenu).ShouldBeTrue(section);
            (contenu.ValueKind == JsonValueKind.Object || contenu.GetArrayLength() > 0).ShouldBeTrue(section);
        }

        export.GetProperty("connexions")[0].GetProperty("comptes").GetArrayLength().ShouldBeGreaterThan(0);
        var texte = export.GetRawText();
        foreach (var id in new[] { a.IdConnexion, a.IdCompte, a.IdPaiement, a.IdCategorie, a.IdRegle, a.IdAbonnement, a.IdAlerte })
        {
            texte.ShouldContain(id.ToString());
        }

        foreach (var id in new[] { b.IdUtilisateur, b.IdConnexion, b.IdCompte, b.IdPaiement, b.IdCategorie, b.IdRegle, b.IdAbonnement, b.IdAlerte })
        {
            texte.ShouldNotContain(id.ToString());
        }
    }

    [Fact]
    public async Task Supprimer_le_compte_vide_chaque_table_de_l_utilisateur_sans_toucher_aux_autres()
    {
        var a = await _donnees.RemplirAsync();
        var b = await _donnees.RemplirAsync();
        var lignesA = await _donnees.LignesParTableAsync(a.IdUtilisateur);
        var lignesB = await _donnees.LignesParTableAsync(b.IdUtilisateur);
        lignesA.Where(t => t.Value == 0).Select(t => t.Key).ShouldBeEmpty("chaque table doit être remplie avant la suppression");
        var lettreA = await LettreMorteAsync(a.IdUtilisateur);
        var lettreB = await LettreMorteAsync(b.IdUtilisateur);

        using var recent = environnement.Api.ClientPour(environnement.Jetons.Creer(a.Import.Sub, authentifieLe: DateTimeOffset.UtcNow.AddSeconds(-30)));
        (await recent.DeleteAsync("/v1/me", _annulation)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Outils.AttendreAsync(
            async () => (await _donnees.LignesParTableAsync(a.IdUtilisateur)).Values.Sum() == 0,
            description: "toutes les données supprimées");

        environnement.Api.Identites.Supprimes.ShouldContain(a.Import.Sub);
        environnement.SaltEdge.ClientsSupprimes.ShouldContain(a.Import.Distante.IdClient);
        (await _donnees.LignesParTableAsync(b.IdUtilisateur)).ShouldBe(lignesB);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM wolverine.wolverine_dead_letters WHERE id = $1", lettreA)).ShouldBe(0);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM wolverine.wolverine_dead_letters WHERE id = $1", lettreB)).ShouldBe(1);
    }

    [Fact]
    public async Task Un_compte_inactif_depuis_24_mois_et_prevenu_est_supprime_par_la_tache_quotidienne()
    {
        var a = await _donnees.RemplirAsync();
        var b = await _donnees.RemplirAsync();
        var lignesB = await _donnees.LignesParTableAsync(b.IdUtilisateur);
        await environnement.ExecuterAsync(
            "UPDATE users.utilisateur SET cree_le = now() - interval '26 months', derniere_connexion_le = now() - interval '25 months', inactivite_signalee_le = now() - interval '31 days' WHERE id_utilisateur = $1",
            a.IdUtilisateur);

        var tache = environnement.Api.Services.GetServices<ITachePlanifiee>().Single(t => t.Nom == "users.inactivite");
        await tache.ExecuterAsync(_annulation);

        await Outils.AttendreAsync(
            async () => (await _donnees.LignesParTableAsync(a.IdUtilisateur)).Values.Sum() == 0,
            description: "toutes les données de l'inactif supprimées");
        environnement.Api.Identites.Supprimes.ShouldContain(a.Import.Sub);
        environnement.SaltEdge.ClientsSupprimes.ShouldContain(a.Import.Distante.IdClient);
        (await _donnees.LignesParTableAsync(b.IdUtilisateur)).ShouldBe(lignesB);
    }

    // Message en échec qui porte l'identifiant de l'utilisateur, comme le corps JSON d'un message de Wolverine.
    private async Task<Guid> LettreMorteAsync(Guid idUtilisateur)
    {
        var id = Guid.NewGuid();
        await environnement.ExecuterAsync(
            "INSERT INTO wolverine.wolverine_dead_letters (id, body, message_type, expires) VALUES ($1, convert_to($2, 'UTF8'), 'essai', now() + interval '30 days')",
            id,
            $"{{\"IdUtilisateur\":\"{idUtilisateur:D}\",\"Libelle\":\"CB BOULANGERIE\"}}");
        return id;
    }
}
