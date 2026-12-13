using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Ledger;

// Graphique des dépenses de bout en bout : répartition, détail d'une catégorie, évolution sur 12 mois. Les paiements
// sont datés de l'avant-dernier mois (« Etudie ») et du dernier, pour rester dans la fenêtre glissante de 12 mois.
public sealed class StatistiquesTests(EnvironnementTests environnement)
{
    private static readonly DateOnly Etudie = DebutMois(BanqueSimulee.AujourdhuiParis()).AddMonths(-2);
    private static readonly DateOnly Suivant = Etudie.AddMonths(1);
    private static readonly string Mois = Etudie.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly LedgerOutils _ledger = new(environnement);

    [Fact]
    public async Task La_repartition_d_un_mois_suit_les_regles_du_graphique()
    {
        var (import, systeme, bio) = await PreparerAsync();
        var repartition = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/repartition?mois={Mois}", _annulation);

        repartition.GetProperty("debut").GetString().ShouldBe(Iso(Etudie));
        repartition.GetProperty("fin").GetString().ShouldBe(Iso(Suivant.AddDays(-1)));
        repartition.GetProperty("devise").GetString().ShouldBe("EUR");
        var lignes = repartition.GetProperty("categories").EnumerateArray().ToDictionary(l => l.GetProperty("idCategorie").GetGuid());
        lignes.Keys.ShouldBe([systeme["courses"], systeme["restaurants_sorties"], systeme["a_classer"]], ignoreOrder: true);
        lignes.Keys.ShouldNotContain(bio);

        lignes[systeme["courses"]].GetProperty("total").GetDecimal().ShouldBe(65m);
        lignes[systeme["courses"]].GetProperty("nombre").GetInt32().ShouldBe(3);
        lignes[systeme["restaurants_sorties"]].GetProperty("total").GetDecimal().ShouldBe(42m);
        lignes[systeme["restaurants_sorties"]].GetProperty("nombreEnAttente").GetInt32().ShouldBe(1);
        lignes[systeme["a_classer"]].GetProperty("total").GetDecimal().ShouldBe(20m);
        repartition.GetProperty("total").GetDecimal().ShouldBe(127m);
        lignes[systeme["courses"]].GetProperty("part").GetDecimal().ShouldBe(Math.Round(65m / 127m, 4));
        repartition.GetProperty("categories")[0].GetProperty("idCategorie").GetGuid().ShouldBe(systeme["courses"]);

        // Loisirs, remboursés (total négatif), sortent de la répartition mais restent visibles dans le détail (RG-STA-03).
        var loisirs = (await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/categories/{systeme["loisirs"]}?mois={Mois}", _annulation))
            .GetProperty("categories").EnumerateArray().Single();
        loisirs.GetProperty("total").GetDecimal().ShouldBe(-15m);
        loisirs.GetProperty("part").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Le_detail_l_evolution_la_devise_et_les_comptes_filtrent_correctement()
    {
        var (import, systeme, bio) = await PreparerAsync();

        var detail = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/categories/{systeme["courses"]}?mois={Mois}", _annulation);
        var lignes = detail.GetProperty("categories").EnumerateArray().ToDictionary(l => l.GetProperty("idCategorie").GetGuid(), l => l.GetProperty("total").GetDecimal());
        lignes.ShouldBe(new Dictionary<Guid, decimal> { [systeme["courses"]] = 40m, [bio] = 25m });
        (await import.Client.GetAsync($"/v1/statistiques/categories/{bio}?mois={Mois}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var evolution = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/categories/{systeme["courses"]}/evolution", _annulation);
        var mois = evolution.GetProperty("mois").EnumerateArray().ToList();
        mois.Count.ShouldBe(12);
        var aujourdhui = BanqueSimulee.AujourdhuiParis();
        (mois[^1].GetProperty("annee").GetInt32(), mois[^1].GetProperty("mois").GetInt32()).ShouldBe((aujourdhui.Year, aujourdhui.Month));
        var etudie = mois.Single(m => m.GetProperty("annee").GetInt32() == Etudie.Year && m.GetProperty("mois").GetInt32() == Etudie.Month);
        (etudie.GetProperty("total").GetDecimal(), etudie.GetProperty("debits").GetDecimal(), etudie.GetProperty("credits").GetDecimal()).ShouldBe((65m, 75m, 10m));
        mois.Single(m => m.GetProperty("annee").GetInt32() == Suivant.Year && m.GetProperty("mois").GetInt32() == Suivant.Month).GetProperty("total").GetDecimal().ShouldBe(99m);
        mois.Where(m => m.GetProperty("mois").GetInt32() != Etudie.Month && m.GetProperty("mois").GetInt32() != Suivant.Month)
            .ShouldAllBe(m => m.GetProperty("total").GetDecimal() == 0m);

        var dollars = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/repartition?mois={Mois}&devise=USD", _annulation);
        dollars.GetProperty("total").GetDecimal().ShouldBe(0m);
        var autreCompte = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/repartition?mois={Mois}&comptes={Guid.NewGuid()}", _annulation);
        autreCompte.GetProperty("categories").GetArrayLength().ShouldBe(0);
        var ceCompte = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/repartition?mois={Mois}&comptes={import.IdCompte}", _annulation);
        ceCompte.GetProperty("total").GetDecimal().ShouldBe(127m);
        var periode = await import.Client.GetFromJsonAsync<JsonElement>($"/v1/statistiques/repartition?debut={Iso(Etudie.AddDays(4))}&fin={Iso(Etudie.AddDays(4))}", _annulation);
        periode.GetProperty("total").GetDecimal().ShouldBe(50m);
        var courant = await import.Client.GetFromJsonAsync<JsonElement>("/v1/statistiques/repartition", _annulation);
        courant.GetProperty("debut").GetString().ShouldBe(new DateOnly(aujourdhui.Year, aujourdhui.Month, 1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("mois=2026-13")]
    [InlineData("mois=2026-1")]
    [InlineData("mois=2026-10&debut=2026-10-01&fin=2026-10-31")]
    [InlineData("debut=2026-10-01")]
    [InlineData("debut=2026-10-02&fin=2026-10-01")]
    [InlineData("debut=2024-10-01&fin=2026-10-01")]
    [InlineData("devise=EU")]
    [InlineData("devise=eur")]
    [InlineData("mois=9998-01")]
    [InlineData("mois=9999-12")]
    [InlineData("debut=9999-01-01&fin=9999-12-31")]
    [InlineData("debut=9998-01-01&fin=9998-01-31")]
    public async Task Une_periode_ou_une_devise_invalide_est_refusee(string filtres)
    {
        using var client = await environnement.UtilisateurPretAsync();
        using var reponse = await client.GetAsync("/v1/statistiques/repartition?" + filtres, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await reponse.CodeErreurAsync()).ShouldBeOneOf("periode-invalide", "devise-invalide");
    }

    [Theory]
    [InlineData("mois=2026-13", "Le mois s'écrit AAAA-MM, par exemple 2026-12.")]
    [InlineData("mois=2026-10&debut=2026-10-01&fin=2026-10-31", "Indiquez un mois (AAAA-MM) ou une période, pas les deux.")]
    public async Task Le_message_d_une_periode_refusee_dit_ce_qui_ne_va_pas(string filtres, string message)
    {
        using var client = await environnement.UtilisateurPretAsync();
        using var reponse = await client.GetAsync("/v1/statistiques/repartition?" + filtres, _annulation);
        (await reponse.Content.ReadFromJsonAsync<JsonElement>(_annulation)).GetProperty("title").GetString().ShouldBe(message);
    }

    [Fact]
    public async Task La_derniere_annee_acceptee_donne_une_reponse()
    {
        using var client = await environnement.UtilisateurPretAsync();
        (await client.GetAsync("/v1/statistiques/repartition?mois=9997-12", _annulation)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/v1/statistiques/repartition?debut=9997-01-01&fin=9997-12-31", _annulation)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Une_periode_de_vingt_quatre_mois_exactement_est_acceptee()
    {
        using var client = await environnement.UtilisateurPretAsync();
        (await client.GetAsync("/v1/statistiques/repartition?debut=2024-10-01&fin=2026-09-30", _annulation)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // Premier jour du mois.
    private static DateOnly DebutMois(DateOnly jour) => new(jour.Year, jour.Month, 1);

    // Date au format ISO.
    private static string Iso(DateOnly jour) => jour.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    // Paiements du mois étudié : courses (débits, remboursement, sous-catégorie), restaurants (dont une attente),
    // à classer (débit et crédit), loisirs remboursés, salaire et virement interne hors dépenses.
    private async Task<(Import Import, IReadOnlyDictionary<string, Guid> Systeme, Guid Bio)> PreparerAsync()
    {
        var bioId = environnement.SaltEdge.NouvelId();
        var internes = environnement.SaltEdge.NouvelId();
        var import = await _ledger.ImporterAsync(c =>
        [
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(4), -50m),
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(6), 10m, Libelle: "REMBOURSEMENT CARREFOUR"),
            new(bioId, c, Etudie.AddDays(7), -25m, Libelle: "BIOCOOP"),
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(8), -30m, Libelle: "LE PETIT BISTROT", Categorie: "restaurants"),
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(9), -12m, Libelle: "LE PETIT BISTROT", Categorie: "restaurants", EnAttente: true),
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(10), -20m, Libelle: "XYZ SARL", Categorie: null),
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(11), 5m, Libelle: "XYZ SARL AVOIR", Categorie: null),
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(12), 15m, Libelle: "CINEMA REMBOURSEMENT", Categorie: "movies_and_music"),
            new(environnement.SaltEdge.NouvelId(), c, Etudie.AddDays(13), 2000m, Libelle: "SALAIRE", Categorie: "salary"),
            new(internes, c, Etudie.AddDays(14), -500m, Libelle: "VERS LIVRET A"),
            new(environnement.SaltEdge.NouvelId(), c, Suivant.AddDays(1), -99m),
        ]);
        var systeme = await _ledger.CategoriesAsync(import.Client);
        var bio = await _ledger.CreerCategorieAsync(import.Client, "Bio", systeme["courses"]);
        (await _ledger.ChoisirAsync(import.Client, await _ledger.IdPaiementAsync(import, bioId), bio)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var interne = await _ledger.IdPaiementAsync(import, internes);
        (await _ledger.ChoisirAsync(import.Client, interne, systeme["virements_internes"])).StatusCode.ShouldBe(HttpStatusCode.OK);
        return (import, systeme, bio);
    }
}
