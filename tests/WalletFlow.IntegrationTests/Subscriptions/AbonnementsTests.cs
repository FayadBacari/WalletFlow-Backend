using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;
using WalletFlow.IntegrationTests.Ledger;
using WalletFlow.Subscriptions.Application;
using WalletFlow.Subscriptions.Application.Ports;

namespace WalletFlow.IntegrationTests.Subscriptions;

// Abonnements de bout en bout : détection après import, rattachement, modification, suppression, activité.
public sealed class AbonnementsTests(EnvironnementTests environnement)
{
    private const string Netflix = "PRLV SEPA NETFLIX";
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly LedgerOutils _ledger = new(environnement);
    private readonly DateOnly _aujourdhui = BanqueSimulee.AujourdhuiParis();

    private FauxSaltEdge SaltEdge => environnement.SaltEdge;

    [Fact]
    public async Task Trois_prelevements_mensuels_deviennent_un_abonnement_a_confirmer()
    {
        var import = await ImporterNetflixAsync();
        var abonnement = await AttendreAbonnementsAsync(import.Client, 1);
        var a = abonnement[0];
        (a.GetProperty("nom").GetString(), a.GetProperty("periodicite").GetString(), a.GetProperty("devise").GetString()).ShouldBe(("NETFLIX", "Mensuelle", "EUR"));
        (a.GetProperty("montantActuel").GetDecimal(), a.GetProperty("decision").GetString(), a.GetProperty("activite").GetString()).ShouldBe((13.49m, "AConfirmer", "Actif"));
        a.GetProperty("dernierPaiementLe").GetString().ShouldBe(Jour(-35));
        a.GetProperty("prochainPaiementLe").GetString().ShouldBe(_aujourdhui.AddDays(-35).AddMonths(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        var detail = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/abonnements/{a.GetProperty("id").GetGuid()}", _annulation);
        detail.GetProperty("historique").GetArrayLength().ShouldBe(1);
        detail.GetProperty("prelevements").GetArrayLength().ShouldBe(3);
    }

    [Fact]
    public async Task Les_debits_suivants_se_rattachent_et_changent_le_montant_actuel()
    {
        var import = await ImporterNetflixAsync();
        var id = (await AttendreAbonnementsAsync(import.Client, 1))[0].GetProperty("id").GetGuid();

        await _ledger.SynchroniserAsync(import, attendus: 6, ajouts: [Transaction(import, -3, -15.99m), Transaction(import, -1, -15.99m)]);
        await Outils.AttendreAsync(
            async () => (await DetailAsync(import.Client, id)).GetProperty("prelevements").GetArrayLength() == 5,
            description: "deux prélèvements rattachés");
        var detail = await DetailAsync(import.Client, id);
        detail.GetProperty("abonnement").GetProperty("montantActuel").GetDecimal().ShouldBe(15.99m);
        detail.GetProperty("abonnement").GetProperty("dernierPaiementLe").GetString().ShouldBe(Jour(-1));
        detail.GetProperty("historique").EnumerateArray().Select(h => h.GetProperty("montant").GetDecimal()).ShouldBe([13.49m, 15.99m]);
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Trois_debits_rattaches_d_un_coup_ne_forment_pas_un_second_abonnement()
    {
        var import = await _ledger.ImporterAsync(c => new[] { -185, -155, -125 }.Select(j => new TransactionFausse(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(j), -13.49m, Libelle: Netflix)));
        var id = (await AttendreAbonnementsAsync(import.Client, 1))[0].GetProperty("id").GetGuid();

        await _ledger.SynchroniserAsync(import, attendus: 6, ajouts: [Transaction(import, -95, -13.49m), Transaction(import, -65, -13.49m), Transaction(import, -35, -13.49m)]);
        await Outils.AttendreAsync(
            async () => (await DetailAsync(import.Client, id)).GetProperty("prelevements").GetArrayLength() == 6,
            description: "trois prélèvements rattachés");
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task L_utilisateur_renomme_confirme_ignore_et_coupe_les_alertes()
    {
        var import = await ImporterNetflixAsync();
        var id = (await AttendreAbonnementsAsync(import.Client, 1))[0].GetProperty("id").GetGuid();

        using (var reponse = await import.Client.PutAsJsonAsync($"/v1/abonnements/{id}", new { nom = " Netflix  famille ", decision = "Ignore", alertesPrix = false }, _annulation))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            var corps = await reponse.Content.ReadFromJsonAsync<JsonElement>(_annulation);
            (corps.GetProperty("nom").GetString(), corps.GetProperty("decision").GetString(), corps.GetProperty("alertesPrix").GetBoolean()).ShouldBe(("Netflix famille", "Ignore", false));
        }

        foreach (var (corps, code) in new (object, string)[]
        {
            (new { nom = "  ", decision = "Confirme", alertesPrix = true }, "nom-invalide"),
            (new { nom = "Netflix", alertesPrix = true }, "decision-invalide"),
            (new { nom = "Netflix", decision = 7, alertesPrix = true }, "decision-invalide"),
            (new { nom = "Netflix", decision = "Confirme" }, "alertes-prix-requis"),
        })
        {
            using var reponse = await import.Client.PutAsJsonAsync($"/v1/abonnements/{id}", corps, _annulation);
            reponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await reponse.CodeErreurAsync()).ShouldBe(code);
        }

        using (var inconnue = await import.Client.PutAsJsonAsync($"/v1/abonnements/{id}", new { nom = "Netflix", decision = "Peut-etre", alertesPrix = true }, _annulation))
        {
            inconnue.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using var pirate = await environnement.UtilisateurPretAsync();
        (await pirate.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).GetArrayLength().ShouldBe(0);
        (await pirate.GetAsync($"/v1/abonnements/{id}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pirate.PutAsJsonAsync($"/v1/abonnements/{id}", new { nom = "Volé", decision = "Confirme", alertesPrix = true }, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await DetailAsync(import.Client, id)).GetProperty("abonnement").GetProperty("nom").GetString().ShouldBe("Netflix famille");
    }

    [Fact]
    public async Task Supprimer_la_connexion_supprime_ses_abonnements()
    {
        var import = await ImporterNetflixAsync();
        await AttendreAbonnementsAsync(import.Client, 1);
        var idConnexion = await environnement.ValeurAsync<Guid>("SELECT id_connexion FROM banking.connexion WHERE identifiant_fournisseur = $1", import.Distante.Id);
        (await import.Client.DeleteAsync($"/v1/connexions/{idConnexion}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await AttendreAbonnementsAsync(import.Client, 0);
    }

    [Fact]
    public async Task L_export_contient_les_abonnements_et_la_suppression_du_compte_les_efface()
    {
        var sub = Guid.NewGuid().ToString();
        var import = await ImporterNetflixAsync(sub);
        await AttendreAbonnementsAsync(import.Client, 1);
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(sub);
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/me/export", _annulation)).GetProperty("abonnements")[0]
            .GetProperty("prelevements").GetArrayLength().ShouldBe(3);

        using var recent = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, authentifieLe: DateTimeOffset.UtcNow.AddSeconds(-30)));
        (await recent.DeleteAsync("/v1/me", _annulation)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE id_utilisateur = $1", idUtilisateur) == 0,
            description: "compte supprimé");
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM subscriptions.abonnement WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(0);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM subscriptions.prelevement WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(0);
    }

    [Fact]
    public async Task La_tache_quotidienne_termine_les_abonnements_sans_paiement_depuis_deux_periodes()
    {
        var import = await ImporterNetflixAsync();
        var id = (await AttendreAbonnementsAsync(import.Client, 1))[0].GetProperty("id").GetGuid();
        await environnement.ExecuterAsync(
            "UPDATE subscriptions.abonnement SET dernier_paiement_le = $2, prochain_paiement_le = $3 WHERE id_abonnement = $1",
            id,
            _aujourdhui.AddMonths(-3),
            _aujourdhui.AddMonths(-2));

        await environnement.Api.PublierAsync(new ActiviteQuotidienneDemandee(DateTimeOffset.UtcNow));
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<string>("SELECT activite FROM subscriptions.abonnement WHERE id_abonnement = $1", id) == "termine",
            description: "abonnement terminé");
        (await import.Client.GetFromJsonAsync<JsonElement>($"/v1/abonnements/{id}", _annulation)).GetProperty("abonnement").GetProperty("activite").GetString().ShouldBe("Termine");
    }

    [Fact]
    public async Task L_export_detaille_chaque_abonnement_comme_son_ecran()
    {
        var import = await _ledger.ImporterAsync(
            c =>
            [
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-95), -13.49m, Libelle: Netflix, Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-65), -13.49m, Libelle: Netflix, Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-35), -15.99m, Libelle: Netflix, Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-90), -10.99m, Libelle: "PRLV SEPA SPOTIFY", Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-60), -10.99m, Libelle: "PRLV SEPA SPOTIFY", Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-30), -10.99m, Libelle: "PRLV SEPA SPOTIFY", Categorie: "streaming"),
            ]);
        var abonnements = await AttendreAbonnementsAsync(import.Client, 2);

        var export = (await import.Client.GetFromJsonAsync<JsonElement>("/v1/me/export", _annulation)).GetProperty("abonnements");

        export.GetArrayLength().ShouldBe(2);
        for (var i = 0; i < 2; i++)
        {
            var detail = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/abonnements/{abonnements[i].GetProperty("id").GetGuid()}", _annulation);
            export[i].GetRawText().ShouldBe(detail.GetRawText());
        }
    }

    [Fact]
    public async Task Le_recalcul_quotidien_ne_vise_que_les_utilisateurs_qui_ont_un_abonnement_actif()
    {
        var actif = await ImporterNetflixAsync();
        var termine = await ImporterNetflixAsync();
        await AttendreAbonnementsAsync(actif.Client, 1);
        var idAbonnement = (await AttendreAbonnementsAsync(termine.Client, 1))[0].GetProperty("id").GetGuid();
        await environnement.ExecuterAsync("UPDATE subscriptions.abonnement SET activite = 'termine' WHERE id_abonnement = $1", idAbonnement);
        var sansAbonnement = await _ledger.ImporterAsync(_ => []);

        var utilisateurs = await environnement.Api.Services.GetRequiredService<IRegistreSubscriptions>().LireUtilisateursActifsAsync(_annulation);

        utilisateurs.ShouldContain(await IdentifiantAsync(actif.Sub));
        utilisateurs.ShouldNotContain(await IdentifiantAsync(termine.Sub));
        utilisateurs.ShouldNotContain(await IdentifiantAsync(sansAbonnement.Sub));
        utilisateurs.ShouldBeUnique();
    }

    // Identifiant interne d'un utilisateur.
    private async Task<Guid> IdentifiantAsync(string sub) =>
        await environnement.ValeurAsync<Guid>("SELECT id_utilisateur FROM users.utilisateur WHERE sub_keycloak = $1", sub);

    // Utilisateur dont la banque a trois prélèvements Netflix mensuels et un achat ponctuel chez Netflix.
    private Task<Import> ImporterNetflixAsync(string? sub = null) =>
        _ledger.ImporterAsync(
            c =>
            [
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-95), -13.49m, Libelle: Netflix, Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-65), -13.49m, Libelle: Netflix, Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-35), -13.49m, Libelle: Netflix, Categorie: "streaming"),
                new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-50), -60m, Libelle: Netflix, Categorie: "streaming"),
            ],
            sub);

    // Paiement Netflix à un nombre de jours d'aujourd'hui.
    private TransactionFausse Transaction(Import import, int jours, decimal montant) =>
        new(SaltEdge.NouvelId(), import.Compte, _aujourdhui.AddDays(jours), montant, Libelle: Netflix, Categorie: "streaming");

    // Attend ce nombre d'abonnements, puis les renvoie.
    private async Task<IReadOnlyList<JsonElement>> AttendreAbonnementsAsync(HttpClient client, int nombre)
    {
        await Outils.AttendreAsync(
            async () => (await client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).GetArrayLength() == nombre,
            description: $"{nombre} abonnement(s)");
        return (await client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).EnumerateArray().ToList();
    }

    // Détail d'un abonnement.
    private async Task<JsonElement> DetailAsync(HttpClient client, Guid id) =>
        await client.GetFromJsonAsync<JsonElement>($"/v1/abonnements/{id}", _annulation);

    // Date à un nombre de jours d'aujourd'hui, au format de l'API.
    private string Jour(int jours) => _aujourdhui.AddDays(jours).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
