using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Ledger;

// Catégories de bout en bout : système, création, niveaux, noms, suppression avec remplacement.
public sealed class CategoriesTests(EnvironnementTests environnement)
{
    private static readonly DateOnly Jour = new(2026, 11, 2);
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly LedgerOutils _ledger = new(environnement);

    [Fact]
    public async Task Les_categories_systeme_sont_offertes_et_ne_se_modifient_pas()
    {
        using var client = await environnement.UtilisateurPretAsync();
        var categories = await client.GetFromJsonAsync<JsonElement>("/v1/categories", _annulation);
        var systeme = categories.EnumerateArray().Where(c => c.GetProperty("estSysteme").GetBoolean()).ToList();
        systeme.Count.ShouldBe(19);
        systeme.Where(c => c.GetProperty("horsDepenses").GetBoolean()).Select(c => c.GetProperty("codeSysteme").GetString())
            .ShouldBe(["revenus", "virements_internes"], ignoreOrder: true);
        var courses = systeme.Single(c => c.GetProperty("codeSysteme").GetString() == "courses").GetProperty("id").GetGuid();

        using (var modification = await client.PutAsJsonAsync($"/v1/categories/{courses}", new { nom = "Bouffe", couleur = "#1E88E5" }, _annulation))
        {
            modification.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await modification.CodeErreurAsync()).ShouldBe("categorie-systeme");
        }

        using var suppression = await client.DeleteAsync($"/v1/categories/{courses}?remplacement={Guid.NewGuid()}", _annulation);
        suppression.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await suppression.CodeErreurAsync()).ShouldBe("categorie-systeme");
    }

    [Theory]
    [InlineData("", "#1E88E5", HttpStatusCode.BadRequest, "nom-invalide")]
    [InlineData("   ", "#1E88E5", HttpStatusCode.BadRequest, "nom-invalide")]
    [InlineData("Un nom beaucoup trop long pour une catégorie !", "#1E88E5", HttpStatusCode.BadRequest, "nom-invalide")]
    [InlineData("Culture", "#123456", HttpStatusCode.BadRequest, "couleur-invalide")]
    [InlineData("Culture", "#1e88e5", HttpStatusCode.BadRequest, "couleur-invalide")]
    [InlineData("courses", "#1E88E5", HttpStatusCode.Conflict, "nom-reserve")]
    [InlineData("SANTE", "#1E88E5", HttpStatusCode.Conflict, "nom-reserve")]
    [InlineData("A\u00DFurances", "#1E88E5", HttpStatusCode.Conflict, "nom-reserve")]
    [InlineData("\uFF33\uFF28\uFF2F\uFF30\uFF30\uFF29\uFF2E\uFF27", "#1E88E5", HttpStatusCode.Conflict, "nom-reserve")]
    public async Task Une_categorie_mal_nommee_ou_mal_coloree_est_refusee(string nom, string couleur, HttpStatusCode statut, string code)
    {
        using var client = await environnement.UtilisateurPretAsync();
        using var reponse = await client.PostAsJsonAsync("/v1/categories", new { nom, couleur }, _annulation);
        reponse.StatusCode.ShouldBe(statut);
        (await reponse.CodeErreurAsync()).ShouldBe(code);
    }

    [Fact]
    public async Task Un_nom_que_la_base_distingue_d_une_categorie_systeme_est_accepte()
    {
        using var client = await environnement.UtilisateurPretAsync();
        using var reponse = await client.PostAsJsonAsync("/v1/categories", new { nom = "Shopping\u0947", couleur = "#1E88E5" }, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Les_niveaux_et_les_noms_sont_controles()
    {
        using var client = await environnement.UtilisateurPretAsync();
        var systeme = await _ledger.CategoriesAsync(client);
        var culture = await _ledger.CreerCategorieAsync(client, "  Culture   et   loisirs ");
        (await _ledger.CategoriesAsync(client)).ShouldContainKey("Culture et loisirs");
        var livres = await _ledger.CreerCategorieAsync(client, "Livres", culture);
        var bio = await _ledger.CreerCategorieAsync(client, "Bio", systeme["courses"]);

        async Task RefuserAsync(object corps, HttpStatusCode statut, string code, Guid? id = null)
        {
            using var reponse = id is null
                ? await client.PostAsJsonAsync("/v1/categories", corps, _annulation)
                : await client.PutAsJsonAsync($"/v1/categories/{id}", corps, _annulation);
            reponse.StatusCode.ShouldBe(statut);
            (await reponse.CodeErreurAsync()).ShouldBe(code);
        }

        await RefuserAsync(new { nom = "CULTURE ET LOISIRS", couleur = "#1E88E5" }, HttpStatusCode.Conflict, "nom-deja-pris");
        await RefuserAsync(new { nom = "Culture et lôisirs", couleur = "#1E88E5" }, HttpStatusCode.Conflict, "nom-deja-pris");
        await RefuserAsync(new { nom = "Poches", couleur = "#1E88E5", idParent = livres }, HttpStatusCode.Conflict, "niveaux-categories");
        await RefuserAsync(new { nom = "Poches", couleur = "#1E88E5", idParent = systeme["a_classer"] }, HttpStatusCode.Conflict, "a-classer-sans-sous-categorie");
        await RefuserAsync(new { nom = "Poches", couleur = "#1E88E5", idParent = Guid.NewGuid() }, HttpStatusCode.NotFound, "parent-introuvable");
        await RefuserAsync(new { nom = "Culture et loisirs", couleur = "#1E88E5", idParent = bio }, HttpStatusCode.Conflict, "niveaux-categories", culture);
        await RefuserAsync(new { nom = "Culture et loisirs", couleur = "#1E88E5", idParent = systeme["courses"] }, HttpStatusCode.Conflict, "categorie-avec-sous-categories", culture);
        await RefuserAsync(new { nom = "Bio", couleur = "#1E88E5", idParent = bio }, HttpStatusCode.BadRequest, "parent-invalide", bio);

        (await _ledger.CreerCategorieAsync(client, "Livres", systeme["loisirs"])).ShouldNotBe(livres);
        using var renommage = await client.PutAsJsonAsync($"/v1/categories/{livres}", new { nom = "Romans", couleur = "#E53935", idParent = culture }, _annulation);
        renommage.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await renommage.Content.ReadFromJsonAsync<JsonElement>(_annulation)).GetProperty("couleur").GetString().ShouldBe("#E53935");
    }

    [Fact]
    public async Task Supprimer_une_categorie_deplace_ses_paiements_et_ses_regles_vers_le_remplacement()
    {
        var id = environnement.SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c => [new(id, c, Jour, -10m, Libelle: "CARTE X1234 CULTURA")]);
        var systeme = await _ledger.CategoriesAsync(import.Client);
        var culture = await _ledger.CreerCategorieAsync(import.Client, "Culture");
        var livres = await _ledger.CreerCategorieAsync(import.Client, "Livres", culture);
        var paiement = await _ledger.IdPaiementAsync(import, id);
        (await _ledger.ChoisirAsync(import.Client, paiement, livres, similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await import.Client.DeleteAsync($"/v1/categories/{culture}?remplacement={systeme["loisirs"]}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using (var sansRemplacement = await import.Client.DeleteAsync($"/v1/categories/{livres}", _annulation))
        {
            sansRemplacement.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await sansRemplacement.CodeErreurAsync()).ShouldBe("remplacement-requis");
        }

        (await import.Client.DeleteAsync($"/v1/categories/{livres}?remplacement={livres}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await import.Client.DeleteAsync($"/v1/categories/{livres}?remplacement={Guid.NewGuid()}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await import.Client.DeleteAsync($"/v1/categories/{livres}?remplacement={systeme["loisirs"]}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var apres = await _ledger.PaiementAsync(import.Client, paiement);
        apres.GetProperty("idCategorie").GetGuid().ShouldBe(systeme["loisirs"]);
        (await import.Client.GetFromJsonAsync<JsonElement>("/v1/regles", _annulation))[0].GetProperty("idCategorie").GetGuid().ShouldBe(systeme["loisirs"]);
        (await import.Client.DeleteAsync($"/v1/categories/{culture}?remplacement={systeme["loisirs"]}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await _ledger.CategoriesAsync(import.Client)).Keys.ShouldNotContain("Culture");
    }

    [Fact]
    public async Task Des_creations_simultanees_du_meme_nom_n_en_gardent_qu_une()
    {
        using var client = await environnement.UtilisateurPretAsync();
        var depart = new TaskCompletionSource();
        var envois = Enumerable.Range(0, 8).Select(i => Task.Run(
            async () =>
            {
                await depart.Task;
                using var reponse = await client.PostAsJsonAsync("/v1/categories", new { nom = i % 2 == 0 ? "Vacances" : "VACANCES", couleur = "#1E88E5" }, _annulation);
                return (reponse.StatusCode, reponse.StatusCode == HttpStatusCode.Created ? null : await reponse.CodeErreurAsync());
            },
            _annulation)).ToList();
        depart.SetResult();
        var resultats = await Task.WhenAll(envois);
        resultats.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        resultats.Where(r => r.StatusCode != HttpStatusCode.Created).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict && r.Item2 == "nom-deja-pris");
    }

    [Fact]
    public async Task Une_sous_categorie_creee_pendant_que_son_parent_descend_d_un_niveau_ne_fait_jamais_trois_niveaux()
    {
        using var client = await environnement.UtilisateurPretAsync();
        for (var essai = 0; essai < 10; essai++)
        {
            var c = await _ledger.CreerCategorieAsync(client, $"C{essai}");
            var d = await _ledger.CreerCategorieAsync(client, $"D{essai}");
            var depart = new TaskCompletionSource();
            var creation = Task.Run(
                async () =>
                {
                    await depart.Task;
                    using var reponse = await client.PostAsJsonAsync("/v1/categories", new { nom = $"S{essai}", couleur = "#1E88E5", idParent = c }, _annulation);
                    return (reponse.StatusCode, reponse.IsSuccessStatusCode ? null : await reponse.CodeErreurAsync());
                },
                _annulation);
            var deplacement = Task.Run(
                async () =>
                {
                    await depart.Task;
                    using var reponse = await client.PutAsJsonAsync($"/v1/categories/{c}", new { nom = $"C{essai}", couleur = "#1E88E5", idParent = d }, _annulation);
                    return (reponse.StatusCode, reponse.IsSuccessStatusCode ? null : await reponse.CodeErreurAsync());
                },
                _annulation);
            depart.SetResult();
            var resultats = await Task.WhenAll(creation, deplacement);

            resultats.Count(r => r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK).ShouldBe(1, $"essai {essai}");
            resultats.Single(r => r.Item2 is not null).Item2.ShouldBeOneOf("niveaux-categories", "categorie-avec-sous-categories");
        }

        (await environnement.ValeurAsync<long>(
            "SELECT count(*) FROM ledger.categorie AS e JOIN ledger.categorie AS p ON p.id_categorie = e.id_parent WHERE p.id_parent IS NOT NULL")).ShouldBe(0);
    }

    [Fact]
    public async Task Deux_deplacements_croises_simultanes_ne_s_interbloquent_pas()
    {
        using var client = await environnement.UtilisateurPretAsync();
        for (var essai = 0; essai < 10; essai++)
        {
            var a = await _ledger.CreerCategorieAsync(client, $"A{essai}");
            var b = await _ledger.CreerCategorieAsync(client, $"B{essai}");
            var depart = new TaskCompletionSource();
            var envois = new[] { (a, b, $"A{essai}"), (b, a, $"B{essai}") }.Select(t => Task.Run(
                async () =>
                {
                    await depart.Task;
                    using var reponse = await client.PutAsJsonAsync($"/v1/categories/{t.Item1}", new { nom = t.Item3, couleur = "#1E88E5", idParent = t.Item2 }, _annulation);
                    return (reponse.StatusCode, reponse.IsSuccessStatusCode ? null : await reponse.CodeErreurAsync());
                },
                _annulation)).ToList();
            depart.SetResult();
            var resultats = await Task.WhenAll(envois);

            resultats.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1, $"essai {essai}");
            resultats.Single(r => r.StatusCode != HttpStatusCode.OK).ShouldBe((HttpStatusCode.Conflict, "niveaux-categories"));
        }
    }

    [Fact]
    public async Task Un_autre_utilisateur_ne_voit_ni_ne_touche_les_categories_d_autrui()
    {
        using var proprietaire = await environnement.UtilisateurPretAsync();
        var culture = await _ledger.CreerCategorieAsync(proprietaire, "Culture");
        using var pirate = await environnement.UtilisateurPretAsync();
        var systeme = await _ledger.CategoriesAsync(pirate);

        systeme.Keys.ShouldNotContain("Culture");
        (await pirate.PutAsJsonAsync($"/v1/categories/{culture}", new { nom = "Volée", couleur = "#1E88E5" }, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pirate.DeleteAsync($"/v1/categories/{culture}?remplacement={systeme["loisirs"]}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var enfant = await pirate.PostAsJsonAsync("/v1/categories", new { nom = "Intrus", couleur = "#1E88E5", idParent = culture }, _annulation);
        enfant.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await pirate.GetAsync($"/v1/statistiques/categories/{culture}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var propre = await _ledger.CreerCategorieAsync(pirate, "Propre");
        using (var remplacement = await pirate.DeleteAsync($"/v1/categories/{propre}?remplacement={culture}", _annulation))
        {
            remplacement.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await remplacement.CodeErreurAsync()).ShouldBe("remplacement-introuvable");
        }
        (await _ledger.CategoriesAsync(proprietaire)).ShouldContainKey("Culture");
    }
}
