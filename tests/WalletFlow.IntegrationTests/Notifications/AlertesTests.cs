using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using WalletFlow.Banking.Contracts;
using WalletFlow.IntegrationTests.Infrastructure;
using WalletFlow.IntegrationTests.Ledger;
using WalletFlow.Notifications.Application;
using WalletFlow.Subscriptions.Contracts;
using WalletFlow.Users.Contracts;

namespace WalletFlow.IntegrationTests.Notifications;

// Alertes de bout en bout : de l'import des paiements à l'alerte affichée et à son e-mail.
public sealed class AlertesTests(EnvironnementTests environnement)
{
    private const string Netflix = "PRLV SEPA NETFLIX";
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly LedgerOutils _ledger = new(environnement);
    private readonly DateOnly _aujourdhui = BanqueSimulee.AujourdhuiParis();

    private FauxSaltEdge SaltEdge => environnement.SaltEdge;

    private BoiteEmails Emails => environnement.Api.Emails;

    [Fact]
    public async Task Un_prelevement_en_double_produit_une_alerte_et_un_email_sans_montant()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        await _ledger.SynchroniserAsync(import, attendus: 5, ajouts: [Transaction(import, -3, -13.49m), Transaction(import, -1, -13.49m)]);

        var alerte = (await AttendreAlertesAsync(import.Client, 1))[0];
        (alerte.GetProperty("type").GetString(), alerte.GetProperty("nom").GetString(), alerte.GetProperty("idAbonnement").GetGuid()).ShouldBe(("Doublon", "NETFLIX", idAbonnement));
        (alerte.GetProperty("montantPrecedent").GetDecimal(), alerte.GetProperty("montant").GetDecimal(), alerte.GetProperty("devise").GetString()).ShouldBe((13.49m, 13.49m, "EUR"));
        (alerte.GetProperty("datePrecedente").GetString(), alerte.GetProperty("date").GetString()).ShouldBe((Jour(-3), Jour(-1)));
        alerte.GetProperty("lueLe").ValueKind.ShouldBe(JsonValueKind.Null);

        var email = await AttendreEmailAsync(import.Sub);
        email.Sujet.ShouldBe("WalletFlow : Prélèvement en double");
        email.Corps.ShouldContain("« NETFLIX »");
        email.Corps.ShouldNotContain("13");
        email.Corps.ShouldNotContain("http");
    }

    [Fact]
    public async Task Une_hausse_de_prix_produit_une_alerte_sauf_si_ses_alertes_sont_coupees_ou_l_abonnement_ignore()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        await _ledger.SynchroniserAsync(import, attendus: 4, ajouts: [Transaction(import, -5, -15.99m)]);
        var alerte = (await AttendreAlertesAsync(import.Client, 1))[0];
        (alerte.GetProperty("type").GetString(), alerte.GetProperty("montantPrecedent").GetDecimal(), alerte.GetProperty("montant").GetDecimal()).ShouldBe(("HaussePrix", 13.49m, 15.99m));
        (await AttendreEmailAsync(import.Sub)).Sujet.ShouldBe("WalletFlow : Hausse de prix");

        (await import.Client.PutAsJsonAsync($"/v1/abonnements/{idAbonnement}", new { nom = "Netflix", decision = "Confirme", alertesPrix = false }, _annulation)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await _ledger.SynchroniserAsync(import, attendus: 5, ajouts: [Transaction(import, 25, -18.99m)]);
        (await import.Client.PutAsJsonAsync($"/v1/abonnements/{idAbonnement}", new { nom = "Netflix", decision = "Ignore", alertesPrix = true }, _annulation)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await _ledger.SynchroniserAsync(import, attendus: 6, ajouts: [Transaction(import, 26, -18.99m)]);
        await AttendreRattachementsAsync(idAbonnement, 6);
        (await AlertesAsync(import.Client)).GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task L_historique_du_premier_import_ne_produit_aucune_alerte()
    {
        var import = await _ledger.ImporterAsync(c =>
        [
            new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-125), -10m, Libelle: Netflix),
            new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-95), -10m, Libelle: Netflix),
            new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-65), -12m, Libelle: Netflix),
            new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-35), -12m, Libelle: Netflix),
            new(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(-33), -12m, Libelle: Netflix),
        ]);
        await Outils.AttendreAsync(
            async () => (await import.Client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).GetArrayLength() == 1,
            description: "abonnement détecté");
        await environnement.AttendreMessagesTraitesAsync((await _ledger.Banque.IdUtilisateurAsync(import.Sub)).ToString());
        (await AlertesAsync(import.Client)).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Un_meme_evenement_ne_produit_qu_une_alerte_et_un_email()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        var doublon = new DoublonDetecte(idUtilisateur, idAbonnement, "Netflix", Guid.NewGuid(), _aujourdhui.AddDays(-2), 13.49m, Guid.NewGuid(), _aujourdhui.AddDays(-1), 13.49m, "EUR");
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => environnement.Api.PublierAsync(doublon)));
        await AttendreAlertesAsync(import.Client, 1);
        await AttendreEmailAsync(import.Sub);
        await environnement.AttendreMessagesTraitesAsync(idUtilisateur.ToString());
        (await AlertesAsync(import.Client)).GetArrayLength().ShouldBe(1);
        Emails.Pour(Adresse(import.Sub)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Sans_e_mail_d_alerte_l_alerte_existe_quand_meme_et_l_avertissement_d_inactivite_part()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        (await import.Client.PutAsJsonAsync("/v1/me/preferences", new { alertesEmail = false }, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        await AttendreAlertesAsync(import.Client, 1);

        await environnement.Api.PublierAsync(new InactiviteSignalee(idUtilisateur, new DateOnly(2027, 1, 10)));
        var email = await AttendreEmailAsync(import.Sub);
        email.Sujet.ShouldBe("WalletFlow : votre compte va être supprimé");
        email.Corps.ShouldContain("10 janvier 2027");
        Emails.Pour(Adresse(import.Sub)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Une_panne_d_envoi_n_empeche_pas_l_alerte_d_exister()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        Emails.Refuser(Adresse(import.Sub), 1);
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        (await AttendreAlertesAsync(import.Client, 1)).Count.ShouldBe(1);
        await AttendreEmailAsync(import.Sub);
        Emails.Pour(Adresse(import.Sub)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Une_adresse_illisible_abandonne_l_e_mail_sans_reprise_et_le_journalise()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        Emails.Illisible(Adresse(import.Sub));
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        await AttendreAlertesAsync(import.Client, 1);
        await Outils.AttendreAsync(
            () => Task.FromResult(environnement.Api.JournalEmails.Lignes(3101, "IdUtilisateur", idUtilisateur.ToString()).Count == 1),
            description: "e-mail abandonné et journalisé");

        Emails.Tentatives(Adresse(import.Sub)).ShouldBe(1);
        Emails.Pour(Adresse(import.Sub)).ShouldBeEmpty();
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM wolverine.wolverine_dead_letters WHERE position(convert_to($1, 'UTF8') IN body) > 0", idUtilisateur.ToString())).ShouldBe(0);
    }

    [Fact]
    public async Task Une_alerte_lue_avant_son_envoi_ne_part_plus_par_e_mail()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        Emails.Refuser(Adresse(import.Sub), 1);
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        var id = (await AttendreAlertesAsync(import.Client, 1))[0].GetProperty("id").GetGuid();
        (await import.Client.PutAsync($"/v1/alertes/{id}/lue", null, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // La reprise de l'envoi a lieu 10 secondes après l'échec ; le message reste à traiter jusque-là.
        await environnement.AttendreMessagesTraitesAsync(idUtilisateur.ToString());
        Emails.Pour(Adresse(import.Sub)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Un_compte_en_cours_de_suppression_ne_recoit_plus_d_alerte()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        await environnement.ExecuterAsync("UPDATE users.utilisateur SET suppression_demandee_le = now() WHERE id_utilisateur = $1", idUtilisateur);
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        await environnement.AttendreMessagesTraitesAsync(idUtilisateur.ToString());
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM notifications.alerte WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(0);
    }

    [Fact]
    public async Task Les_alertes_se_lisent_se_suppriment_et_restent_privees()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        for (var i = 0; i < 3; i++)
        {
            await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui.AddDays(-i), 15.99m + i, "EUR"));
        }

        var alertes = await AttendreAlertesAsync(import.Client, 3);
        var page = await import.Client.GetFromJsonAsync<JsonElement>("/v1/alertes?taille=2", _annulation);
        (page.GetProperty("alertes").GetArrayLength(), page.GetProperty("nonLues").GetInt32()).ShouldBe((2, 3));
        var suite = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/alertes?taille=2&apres={page.GetProperty("suivant").GetString()}", _annulation);
        suite.GetProperty("alertes").GetArrayLength().ShouldBe(1);
        suite.GetProperty("suivant").ValueKind.ShouldBe(JsonValueKind.Null);

        var id = alertes[0].GetProperty("id").GetGuid();
        (await import.Client.PutAsync($"/v1/alertes/{id}/lue", null, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await import.Client.PutAsync($"/v1/alertes/{id}/lue", null, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var nonLues = await import.Client.GetFromJsonAsync<JsonElement>("/v1/alertes?nonLues=true", _annulation);
        (nonLues.GetProperty("alertes").GetArrayLength(), nonLues.GetProperty("nonLues").GetInt32()).ShouldBe((2, 2));

        using var pirate = await environnement.UtilisateurPretAsync();
        (await pirate.GetFromJsonAsync<JsonElement>("/v1/alertes", _annulation)).GetProperty("alertes").GetArrayLength().ShouldBe(0);
        (await pirate.PutAsync($"/v1/alertes/{id}/lue", null, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pirate.DeleteAsync($"/v1/alertes/{id}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await import.Client.DeleteAsync($"/v1/alertes/{id}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await import.Client.DeleteAsync($"/v1/alertes/{id}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AlertesAsync(import.Client)).GetArrayLength().ShouldBe(2);

        foreach (var (requete, code) in new[] { ("taille=0", "taille-invalide"), ("taille=201", "taille-invalide"), ("apres=xyz", "curseur-invalide"), ("apres=" + new string('A', 120), "curseur-invalide") })
        {
            using var reponse = await import.Client.GetAsync("/v1/alertes?" + requete, _annulation);
            reponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await reponse.CodeErreurAsync()).ShouldBe(code);
        }
    }

    [Fact]
    public async Task Les_alertes_de_connexion_visent_une_connexion_existante_et_partent_avec_elle()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        var idConnexion = await environnement.ValeurAsync<Guid>("SELECT id_connexion FROM banking.connexion WHERE identifiant_fournisseur = $1", import.Distante.Id);
        await environnement.Api.PublierAsync(new ConsentementBientotExpire(idUtilisateur, idConnexion, "Revolut", _aujourdhui.AddDays(7)));
        await environnement.Api.PublierAsync(new ConsentementExpire(idUtilisateur, Guid.NewGuid(), "Inconnue", _aujourdhui));
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, Guid.NewGuid(), "Disparu", 1m, Guid.NewGuid(), _aujourdhui, 2m, "EUR"));
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        var alertes = await AttendreAlertesAsync(import.Client, 2);
        alertes.Select(a => a.GetProperty("type").GetString()).ShouldBe(["ConsentementBientotExpire", "HaussePrix"], ignoreOrder: true);
        (await AttendreEmailAsync(import.Sub, "Accès à votre banque bientôt expiré")).Corps.ShouldContain("« Revolut »");

        (await import.Client.DeleteAsync($"/v1/connexions/{idConnexion}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await AttendreAlertesAsync(import.Client, 0);
    }

    [Fact]
    public async Task L_export_contient_les_alertes_la_suppression_du_compte_et_la_purge_les_effacent()
    {
        var (import, idAbonnement) = await AbonnementNetflixAsync();
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        await AttendreAlertesAsync(import.Client, 1);
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/me/export", _annulation)).GetProperty("alertes").GetArrayLength().ShouldBe(1);

        var ancienne = Guid.NewGuid();
        await environnement.ExecuterAsync(
            "INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_connexion, type, cle_evenement, nom_sujet, date_evenement, cree_le) VALUES ($1, $2, $3, 'consentement_expire', $4, 'Revolut', current_date, now() - interval '12 months 1 day')",
            ancienne, idUtilisateur, Guid.NewGuid(), "essai:" + ancienne.ToString("N"));
        await environnement.Api.PublierAsync(new PurgeAlertesDemandee(DateTimeOffset.UtcNow));
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM notifications.alerte WHERE id_alerte = $1", ancienne) == 0,
            description: "alerte ancienne purgée");
        (await AlertesAsync(import.Client)).GetArrayLength().ShouldBe(1);

        using var recent = environnement.Api.ClientPour(environnement.Jetons.Creer(import.Sub, authentifieLe: DateTimeOffset.UtcNow.AddSeconds(-30)));
        (await recent.DeleteAsync("/v1/me", _annulation)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE id_utilisateur = $1", idUtilisateur) == 0,
            description: "compte supprimé");
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM notifications.alerte WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(0);

        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), _aujourdhui, 15.99m, "EUR"));
        await environnement.AttendreMessagesTraitesAsync(idUtilisateur.ToString());
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM notifications.alerte WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(0);
    }

    // Utilisateur avec un abonnement Netflix mensuel détecté (13,49 €, dernier prélèvement il y a 35 jours).
    private async Task<(Import Import, Guid IdAbonnement)> AbonnementNetflixAsync()
    {
        var import = await _ledger.ImporterAsync(c => new[] { -95, -65, -35 }.Select(j => new TransactionFausse(SaltEdge.NouvelId(), c, _aujourdhui.AddDays(j), -13.49m, Libelle: Netflix)));
        await Outils.AttendreAsync(
            async () => (await import.Client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).GetArrayLength() == 1,
            description: "abonnement détecté");
        var id = (await import.Client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation))[0].GetProperty("id").GetGuid();
        return (import, id);
    }

    // Paiement Netflix à un nombre de jours d'aujourd'hui.
    private TransactionFausse Transaction(Import import, int jours, decimal montant) =>
        new(SaltEdge.NouvelId(), import.Compte, _aujourdhui.AddDays(jours), montant, Libelle: Netflix);

    // Alertes de la première page.
    private async Task<JsonElement> AlertesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/v1/alertes", _annulation)).GetProperty("alertes");

    // Attend ce nombre d'alertes, puis les renvoie.
    private async Task<IReadOnlyList<JsonElement>> AttendreAlertesAsync(HttpClient client, int nombre)
    {
        await Outils.AttendreAsync(async () => (await AlertesAsync(client)).GetArrayLength() == nombre, description: $"{nombre} alerte(s)");
        return (await AlertesAsync(client)).EnumerateArray().ToList();
    }

    // Attend le nombre de prélèvements de l'abonnement.
    private Task AttendreRattachementsAsync(Guid idAbonnement, int nombre) =>
        Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM subscriptions.prelevement WHERE id_abonnement = $1", idAbonnement) == nombre,
            description: $"{nombre} prélèvements");

    // Attend un e-mail pour l'utilisateur, au sujet contenant le texte donné.
    private async Task<WalletFlow.Notifications.Application.Ports.EmailSortant> AttendreEmailAsync(string sub, string sujet = "")
    {
        await Outils.AttendreAsync(() => Task.FromResult(Emails.Pour(Adresse(sub)).Any(e => e.Sujet.Contains(sujet, StringComparison.Ordinal))), description: "e-mail envoyé");
        return Emails.Pour(Adresse(sub)).Last(e => e.Sujet.Contains(sujet, StringComparison.Ordinal));
    }

    // Adresse e-mail d'un utilisateur de test.
    private static string Adresse(string sub) => sub + "@exemple.fr";

    // Date à un nombre de jours d'aujourd'hui, au format de l'API.
    private string Jour(int jours) => _aujourdhui.AddDays(jours).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
