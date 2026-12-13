using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Ledger;

// Paiements de bout en bout : import, liste, attentes, choix de catégorie et règles de classement.
public sealed class PaiementsTests(EnvironnementTests environnement)
{
    private static readonly DateOnly Jour = new(2026, 11, 2);
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly LedgerOutils _ledger = new(environnement);

    private FauxSaltEdge SaltEdge => environnement.SaltEdge;

    [Fact]
    public async Task Les_paiements_importes_sont_classes_et_listes_du_plus_recent_au_plus_ancien()
    {
        var import = await _ledger.ImporterAsync(c =>
        [
            new(SaltEdge.NouvelId(), c, Jour, -20m),
            new(SaltEdge.NouvelId(), c, Jour.AddDays(1), -15.99m, Libelle: "NETFLIX.COM", Categorie: null, Mcc: "4899", MontantOrigine: -16.99m, DeviseOrigine: "USD", Marchand: "netflix"),
            new(SaltEdge.NouvelId(), c, Jour.AddDays(2), 2000m, Libelle: "VIR SEPA SALAIRE ACME", Categorie: "salary"),
            new(SaltEdge.NouvelId(), c, Jour.AddDays(2), -7m, Libelle: "DIVERS", Categorie: "uncategorized"),
            new(SaltEdge.NouvelId(), c, Jour.AddDays(3), -40m, EnAttente: true),
        ]);
        var categories = await _ledger.CategoriesAsync(import.Client);
        var tous = await _ledger.TousAsync(import.Client, taille: 2);

        tous.Count.ShouldBe(5);
        var cles = tous.Select(p => (p.GetProperty("dateOperation").GetString(), p.GetProperty("id").GetGuid())).ToList();
        cles.ShouldBe(cles.OrderByDescending(c => c.Item1, StringComparer.Ordinal).ThenByDescending(c => c.Item2).ToList());
        cles.Select(c => c.Item2).Distinct().Count().ShouldBe(5);

        JsonElement Par(string libelle) => tous.Single(p => p.GetProperty("libelle").GetString() == libelle && p.GetProperty("statut").GetString() == "Comptabilise");
        var carrefour = Par("CARTE X1234 CARREFOUR");
        carrefour.GetProperty("idCategorie").GetGuid().ShouldBe(categories["courses"]);
        carrefour.GetProperty("nomMarchand").GetString().ShouldBe("CARREFOUR");
        carrefour.GetProperty("sourceCategorie").GetString().ShouldBe("Defaut");
        var netflix = Par("NETFLIX.COM");
        netflix.GetProperty("idCategorie").GetGuid().ShouldBe(categories["abonnements"]);
        (netflix.GetProperty("montantOrigine").GetDecimal(), netflix.GetProperty("deviseOrigine").GetString()).ShouldBe((-16.99m, "USD"));
        Par("VIR SEPA SALAIRE ACME").GetProperty("idCategorie").GetGuid().ShouldBe(categories["revenus"]);
        Par("DIVERS").GetProperty("idCategorie").GetGuid().ShouldBe(categories["a_classer"]);
        tous.Single(p => p.GetProperty("statut").GetString() == "EnAttente").GetProperty("montant").GetDecimal().ShouldBe(-40m);

        (await _ledger.TousAsync(import.Client, filtres: "&statut=EnAttente")).Count.ShouldBe(1);
        (await _ledger.TousAsync(import.Client, filtres: $"&categorie={categories["courses"]}")).Count.ShouldBe(2);
        (await _ledger.TousAsync(import.Client, filtres: $"&debut={Jour.AddDays(2):yyyy-MM-dd}&fin={Jour.AddDays(2):yyyy-MM-dd}")).Count.ShouldBe(2);
        (await _ledger.TousAsync(import.Client, filtres: $"&comptes={Guid.NewGuid()}")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("taille=0", "taille-invalide")]
    [InlineData("taille=201", "taille-invalide")]
    [InlineData("apres=pas-un-curseur", "curseur-invalide")]
    [InlineData("apres=MjAyNi0xMS0wMnx4eHg", "curseur-invalide")]
    [InlineData("debut=2026-11-02&fin=2026-11-01", "periode-invalide")]
    [InlineData("statut=99", "statut-invalide")]
    public async Task Une_liste_mal_demandee_est_refusee(string filtres, string code)
    {
        using var client = await environnement.UtilisateurPretAsync();
        using var reponse = await client.GetAsync("/v1/paiements?" + filtres, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await reponse.CodeErreurAsync()).ShouldBe(code);
    }

    [Fact]
    public async Task Une_attente_comptabilisee_sous_un_autre_identifiant_garde_le_choix_et_une_attente_annulee_disparait()
    {
        string p1 = SaltEdge.NouvelId(), p2 = SaltEdge.NouvelId(), p3 = SaltEdge.NouvelId(), q1 = string.Empty;
        var import = await _ledger.ImporterAsync(c =>
        [
            new(SaltEdge.NouvelId(), c, Jour, -20m),
            new(p1, c, Jour.AddDays(2), -40m, EnAttente: true),
            new(p2, c, Jour.AddDays(3), -15m, Libelle: "UBER TRIP", Categorie: "taxi", EnAttente: true),
            new(p3, c, Jour.AddDays(3), -9m, Libelle: "CAFE DE FLORE", Categorie: "coffee_shops", EnAttente: true),
        ]);
        var categories = await _ledger.CategoriesAsync(import.Client);
        using (var choix = await _ledger.ChoisirAsync(import.Client, await _ledger.IdPaiementAsync(import, p1), categories["loisirs"]))
        {
            choix.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        q1 = SaltEdge.NouvelId();
        await _ledger.SynchroniserAsync(
            import,
            attendus: 3,
            ajouts: [new(q1, import.Compte, Jour.AddDays(4), -43.5m, Libelle: "CB CARREFOUR 04/11"), new(p3, import.Compte, Jour.AddDays(3), -9.5m, Libelle: "CAFE DE FLORE", Categorie: "coffee_shops", EnAttente: true)],
            retraits: [p1, p2, p3]);

        var comptabilise = await _ledger.PaiementAsync(import.Client, await _ledger.IdPaiementAsync(import, q1));
        comptabilise.GetProperty("idCategorie").GetGuid().ShouldBe(categories["loisirs"]);
        comptabilise.GetProperty("sourceCategorie").GetString().ShouldBe("Manuelle");
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM ledger.paiement WHERE id_compte = $1 AND identifiant_fournisseur IN ($2, $3)", import.IdCompte, p1, p2)).ShouldBe(0);
        var attente = await _ledger.PaiementAsync(import.Client, await _ledger.IdPaiementAsync(import, p3));
        (attente.GetProperty("montant").GetDecimal(), attente.GetProperty("statut").GetString()).ShouldBe((-9.5m, "EnAttente"));
    }

    [Fact]
    public async Task Le_choix_fait_sur_une_attente_disparue_passe_au_paiement_comptabilise_d_une_synchronisation_suivante()
    {
        var p1 = SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(SaltEdge.NouvelId(), c, Jour, -20m), new(p1, c, Jour.AddDays(2), -40m, Libelle: "CB CARREFOUR", EnAttente: true)]);
        var categories = await _ledger.CategoriesAsync(import.Client);
        (await _ledger.ChoisirAsync(import.Client, await _ledger.IdPaiementAsync(import, p1), categories["loisirs"])).StatusCode.ShouldBe(HttpStatusCode.OK);

        await _ledger.SynchroniserAsync(import, attendus: 1, retraits: [p1]);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM ledger.choix_attente WHERE id_compte = $1", import.IdCompte)).ShouldBe(1);
        var export = await import.Client.GetFromJsonAsync<JsonElement>("/v1/me/export", _annulation);
        export.GetProperty("choixEnAttente").GetArrayLength().ShouldBe(1);

        var q1 = SaltEdge.NouvelId();
        await _ledger.SynchroniserAsync(import, attendus: 2, ajouts: [new(q1, import.Compte, Jour.AddDays(3), -41m, Libelle: "CB CARREFOUR 05/11")]);
        var comptabilise = await _ledger.PaiementAsync(import.Client, await _ledger.IdPaiementAsync(import, q1));
        comptabilise.GetProperty("idCategorie").GetGuid().ShouldBe(categories["loisirs"]);
        comptabilise.GetProperty("sourceCategorie").GetString().ShouldBe("Manuelle");
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM ledger.choix_attente WHERE id_compte = $1", import.IdCompte)).ShouldBe(0);
    }

    [Fact]
    public async Task Une_regle_classe_les_paiements_du_marchand_sauf_les_choix_un_par_un_puis_rend_la_main_a_sa_suppression()
    {
        var ids = Enumerable.Range(0, 4).Select(_ => SaltEdge.NouvelId()).ToList();
        var import = await _ledger.ImporterAsync(c =>
        [
            new(ids[0], c, Jour, -10m, Libelle: "CARTE X1234 FNAC PARIS", Categorie: "shopping"),
            new(ids[1], c, Jour.AddDays(1), -20m, Libelle: "CARTE X5678 FNAC PARIS", Categorie: "shopping"),
            new(ids[2], c, Jour.AddDays(2), -30m, Libelle: "FNAC PARIS", Categorie: "shopping"),
            new(ids[3], c, Jour.AddDays(3), -40m, Libelle: "CARTE X1234 FNAC PARIS", Categorie: "shopping", EnAttente: true),
            new(SaltEdge.NouvelId(), c, Jour, -50m),
        ]);
        var categories = await _ledger.CategoriesAsync(import.Client);
        var culture = await _ledger.CreerCategorieAsync(import.Client, "Culture");
        var f = new List<Guid>();
        foreach (var id in ids)
        {
            f.Add(await _ledger.IdPaiementAsync(import, id));
        }

        (await _ledger.ChoisirAsync(import.Client, f[0], categories["loisirs"])).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _ledger.ChoisirAsync(import.Client, f[1], culture, similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await VerifierAsync(import.Client, f[0], categories["loisirs"], "Manuelle");
        foreach (var id in f.Skip(1))
        {
            await VerifierAsync(import.Client, id, culture, "Regle");
        }

        var regles = await import.Client.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation);
        regles.GetArrayLength().ShouldBe(1);
        regles[0].GetProperty("cleMarchand").GetString().ShouldBe("lib:FNAC PARIS");
        regles[0].GetProperty("nomMarchand").GetString().ShouldBe("FNAC PARIS");

        var f5 = SaltEdge.NouvelId();
        await _ledger.SynchroniserAsync(import, attendus: 6, ajouts: [new(f5, import.Compte, Jour.AddDays(5), -60m, Libelle: "CARTE X9999 FNAC PARIS", Categorie: "shopping")]);
        await VerifierAsync(import.Client, await _ledger.IdPaiementAsync(import, f5), culture, "Regle");

        using (var annulation = await import.Client.DeleteAsync($"/v1/paiements/{f[0]}/categorie", _annulation))
        {
            annulation.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await VerifierAsync(import.Client, f[0], culture, "Regle");
        (await _ledger.ChoisirAsync(import.Client, f[2], categories["loisirs"], similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation)).GetArrayLength().ShouldBe(1);
        await VerifierAsync(import.Client, f[0], categories["loisirs"], "Regle");
        (await _ledger.ChoisirAsync(import.Client, f[1], culture)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var idRegle = regles[0].GetProperty("id").GetGuid();
        using (var suppression = await import.Client.DeleteAsync($"/v1/regles/{idRegle}", _annulation))
        {
            suppression.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        await VerifierAsync(import.Client, f[0], categories["shopping"], "Defaut");
        await VerifierAsync(import.Client, f[1], culture, "Manuelle");
        await VerifierAsync(import.Client, f[3], categories["shopping"], "Defaut");
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation)).GetArrayLength().ShouldBe(0);

        (await _ledger.ChoisirAsync(import.Client, f[1], categories["loisirs"], similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await VerifierAsync(import.Client, f[1], categories["loisirs"], "Regle");
    }

    [Fact]
    public async Task Une_attente_comptabilisee_sous_le_meme_identifiant_est_mise_a_jour_sur_place()
    {
        var comptabilise = SaltEdge.NouvelId();
        var attente = SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(comptabilise, c, Jour, -20m), new(attente, c, Jour.AddDays(1), -40m, EnAttente: true)]);
        var categories = await _ledger.CategoriesAsync(import.Client);
        var id = await _ledger.IdPaiementAsync(import, attente);
        (await _ledger.ChoisirAsync(import.Client, id, categories["loisirs"])).StatusCode.ShouldBe(HttpStatusCode.OK);

        await _ledger.SynchroniserAsync(import, attendus: 2, ajouts: [new(attente, import.Compte, Jour.AddDays(2), -41m)], retraits: [attente]);
        await Outils.AttendreAsync(
            async () => (await _ledger.PaiementAsync(import.Client, id)).GetProperty("statut").GetString() == "Comptabilise",
            description: "attente comptabilisée");
        var paiement = await _ledger.PaiementAsync(import.Client, id);
        (paiement.GetProperty("montant").GetDecimal(), paiement.GetProperty("dateOperation").GetString()).ShouldBe((-41m, "2026-11-04"));
        (paiement.GetProperty("idCategorie").GetGuid(), paiement.GetProperty("sourceCategorie").GetString()).ShouldBe((categories["loisirs"], "Manuelle"));
    }

    [Fact]
    public async Task Supprimer_le_compte_pendant_un_import_ne_laisse_aucun_paiement()
    {
        var sub = Guid.NewGuid().ToString();
        var import = await _ledger.ImporterAsync(c => [new(SaltEdge.NouvelId(), c, Jour, -9m, Libelle: "CB BOULANGERIE PAUL")], sub);
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(sub);
        var repere = SaltEdge.NouvelId();
        var suffixe = Guid.NewGuid().ToString("N")[..8];
        await environnement.ExecuterAsync($$"""
            CREATE FUNCTION commun.essai_ralentir_{{suffixe}}() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN
                IF NEW.identifiant_fournisseur = '{{repere}}' THEN PERFORM pg_catalog.pg_sleep(1.5); END IF;
                RETURN NEW;
            END $f$;
            CREATE TRIGGER essai_ralentir_{{suffixe}} BEFORE INSERT ON ledger.paiement
                FOR EACH ROW EXECUTE FUNCTION commun.essai_ralentir_{{suffixe}}();
            """);
        try
        {
            import.Distante.Transactions.Add(new TransactionFausse(repere, import.Compte, Jour.AddDays(1), -3m, Libelle: "CB BOULANGERIE PAUL"));
            await _ledger.Banque.SynchroniserAsync(import.Distante);
            await Outils.AttendreAsync(
                async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND datname = current_database()") > 0,
                description: "import en cours");
            using var recent = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, authentifieLe: DateTimeOffset.UtcNow.AddSeconds(-30)));
            (await recent.DeleteAsync("/v1/me", _annulation)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
            await Outils.AttendreAsync(
                async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE id_utilisateur = $1", idUtilisateur) == 0,
                description: "compte supprimé");
            await Outils.AttendreAsync(
                async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND datname = current_database()") == 0,
                description: "import terminé");
            await environnement.AttendreMessagesTraitesAsync(idUtilisateur.ToString());
        }
        finally
        {
            await environnement.ExecuterAsync($"DROP TRIGGER essai_ralentir_{suffixe} ON ledger.paiement; DROP FUNCTION commun.essai_ralentir_{suffixe}();");
        }

        (await environnement.ValeurAsync<long>("SELECT count(*) FROM ledger.paiement WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(0);
    }

    [Fact]
    public async Task Une_regle_posee_pendant_un_import_s_applique_aussi_aux_paiements_importes()
    {
        var premier = SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(premier, c, Jour, -9m, Libelle: "CARTE X1234 BOULANGERIE PAUL")]);
        var categories = await _ledger.CategoriesAsync(import.Client);
        var idPremier = await _ledger.IdPaiementAsync(import, premier);
        var repere = SaltEdge.NouvelId();
        var suffixe = Guid.NewGuid().ToString("N")[..8];

        // L'import dort sur le paiement repère, après avoir lu les règles et avant de valider sa transaction.
        await environnement.ExecuterAsync($$"""
            CREATE FUNCTION commun.essai_ralentir_{{suffixe}}() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN
                IF NEW.identifiant_fournisseur = '{{repere}}' THEN PERFORM pg_catalog.pg_sleep(1.5); END IF;
                RETURN NEW;
            END $f$;
            CREATE TRIGGER essai_ralentir_{{suffixe}} BEFORE INSERT ON ledger.paiement
                FOR EACH ROW EXECUTE FUNCTION commun.essai_ralentir_{{suffixe}}();
            """);
        try
        {
            var ajouts = Enumerable.Range(0, 20).Select(i => new TransactionFausse(SaltEdge.NouvelId(), import.Compte, Jour.AddDays(1 + i), -1m - i, Libelle: "CB BOULANGERIE PAUL")).ToList();
            ajouts.Add(new TransactionFausse(repere, import.Compte, Jour.AddDays(25), -3m, Libelle: "CB BOULANGERIE PAUL"));
            var synchro = _ledger.SynchroniserAsync(import, attendus: 22, ajouts: ajouts);
            await Outils.AttendreAsync(
                async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'PgSleep' AND datname = current_database()") > 0,
                description: "import en cours");
            (await _ledger.ChoisirAsync(import.Client, idPremier, categories["restaurants_sorties"], similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
            await synchro;
        }
        finally
        {
            await environnement.ExecuterAsync($"DROP TRIGGER essai_ralentir_{suffixe} ON ledger.paiement; DROP FUNCTION commun.essai_ralentir_{suffixe}();");
        }

        (await environnement.ValeurAsync<long>(
            "SELECT count(*) FROM ledger.paiement WHERE id_compte = $1 AND id_categorie <> $2", import.IdCompte, categories["restaurants_sorties"])).ShouldBe(0);
    }

    [Fact]
    public async Task Une_regle_demande_un_marchand_connu_et_une_categorie_visible()
    {
        var sansMarchand = SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(sansMarchand, c, Jour, -10m, Libelle: "12345678")]);
        var autre = await _ledger.ImporterAsync(c => [new(SaltEdge.NouvelId(), c, Jour, -10m)]);
        var categorieAutre = await _ledger.CreerCategorieAsync(autre.Client, "Privée");
        var categories = await _ledger.CategoriesAsync(import.Client);
        var id = await _ledger.IdPaiementAsync(import, sansMarchand);

        using (var reponse = await _ledger.ChoisirAsync(import.Client, id, categories["loisirs"], similaires: true))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await reponse.CodeErreurAsync()).ShouldBe("marchand-inconnu");
        }

        foreach (var cible in new[] { Guid.NewGuid(), categorieAutre })
        {
            using var reponse = await _ledger.ChoisirAsync(import.Client, id, cible);
            reponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await reponse.CodeErreurAsync()).ShouldBe("categorie-introuvable");
        }

        (await _ledger.PaiementAsync(import.Client, id)).GetProperty("idCategorie").GetGuid().ShouldBe(categories["courses"]);
    }

    [Fact]
    public async Task Des_choix_simultanes_sur_un_meme_marchand_laissent_une_seule_regle_coherente()
    {
        var ids = Enumerable.Range(0, 8).Select(_ => SaltEdge.NouvelId()).ToList();
        var import = await _ledger.ImporterAsync(c => ids.Select((id, i) => new TransactionFausse(id, c, Jour.AddDays(i), -5m - i, Libelle: "PAYPAL *STEAM GAMES")));
        var categories = await _ledger.CategoriesAsync(import.Client);
        var cibles = new[] { categories["loisirs"], categories["shopping"] };
        var paiements = new List<Guid>();
        foreach (var id in ids)
        {
            paiements.Add(await _ledger.IdPaiementAsync(import, id));
        }

        var depart = new TaskCompletionSource();
        var envois = paiements.Select((p, i) => Task.Run(
            async () =>
            {
                await depart.Task;
                using var reponse = await _ledger.ChoisirAsync(import.Client, p, cibles[i % 2], similaires: true);
                return reponse.StatusCode;
            },
            _annulation)).ToList();
        depart.SetResult();
        (await Task.WhenAll(envois)).ShouldAllBe(code => code == HttpStatusCode.OK);

        var regles = await import.Client.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation);
        regles.GetArrayLength().ShouldBe(1);
        var finale = regles[0].GetProperty("idCategorie").GetGuid();
        foreach (var p in paiements)
        {
            await VerifierAsync(import.Client, p, finale, "Regle");
        }
    }

    [Fact]
    public async Task Un_autre_utilisateur_ne_voit_ni_ne_touche_les_paiements_ni_les_regles_d_autrui()
    {
        var id = SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(id, c, Jour, -10m, Libelle: "CARTE X1234 DECATHLON")]);
        var categories = await _ledger.CategoriesAsync(import.Client);
        var paiement = await _ledger.IdPaiementAsync(import, id);
        (await _ledger.ChoisirAsync(import.Client, paiement, categories["loisirs"], similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var regle = (await import.Client.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation))[0].GetProperty("id").GetGuid();

        using var pirate = await environnement.UtilisateurPretAsync();
        (await _ledger.TousAsync(pirate)).ShouldBeEmpty();
        (await pirate.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation)).GetArrayLength().ShouldBe(0);
        (await pirate.GetAsync($"/v1/paiements/{paiement}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _ledger.ChoisirAsync(pirate, paiement, categories["shopping"])).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pirate.DeleteAsync($"/v1/paiements/{paiement}/categorie", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pirate.DeleteAsync($"/v1/regles/{regle}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await VerifierAsync(import.Client, paiement, categories["loisirs"], "Regle");
    }

    [Fact]
    public async Task Supprimer_la_connexion_supprime_ses_paiements_mais_garde_categories_et_regles()
    {
        var id = SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(id, c, Jour, -10m, Libelle: "CARTE X1234 LEROY MERLIN"), new(SaltEdge.NouvelId(), c, Jour, -3m, EnAttente: true)]);
        var maison = await _ledger.CreerCategorieAsync(import.Client, "Maison");
        (await _ledger.ChoisirAsync(import.Client, await _ledger.IdPaiementAsync(import, id), maison, similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var idConnexion = await environnement.ValeurAsync<Guid>("SELECT id_connexion FROM banking.connexion WHERE identifiant_fournisseur = $1", import.Distante.Id);

        using (var reponse = await import.Client.DeleteAsync($"/v1/connexions/{idConnexion}", _annulation))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        await _ledger.AttendrePaiementsAsync(import, 0);
        (await _ledger.CategoriesAsync(import.Client)).ShouldContainKey("Maison");
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation)).GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task L_export_contient_le_ledger_et_la_suppression_du_compte_l_efface()
    {
        var sub = Guid.NewGuid().ToString();
        var id = SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(id, c, Jour, -10m, Libelle: "CARTE X1234 IKEA")], sub);
        var maison = await _ledger.CreerCategorieAsync(import.Client, "Maison");
        (await _ledger.ChoisirAsync(import.Client, await _ledger.IdPaiementAsync(import, id), maison, similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(sub);

        var export = await import.Client.GetFromJsonAsync<JsonElement>("/v1/me/export", _annulation);
        var texte = export.GetRawText();
        texte.ShouldContain("CARTE X1234 IKEA");
        texte.ShouldContain("Maison");
        texte.ShouldContain("lib:IKEA");

        using var recent = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, authentifieLe: DateTimeOffset.UtcNow.AddSeconds(-30)));
        (await recent.DeleteAsync("/v1/me", _annulation)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE id_utilisateur = $1", idUtilisateur) == 0,
            description: "compte supprimé");
        foreach (var table in new[] { "paiement", "regle_classement", "categorie" })
        {
            (await environnement.ValeurAsync<long>($"SELECT count(*) FROM ledger.{table} WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(0, table);
        }
    }

    // Vérifie la catégorie et son origine pour un paiement.
    private async Task VerifierAsync(HttpClient client, Guid idPaiement, Guid categorie, string source)
    {
        var paiement = await _ledger.PaiementAsync(client, idPaiement);
        (paiement.GetProperty("idCategorie").GetGuid(), paiement.GetProperty("sourceCategorie").GetString()).ShouldBe((categorie, source));
    }
}
