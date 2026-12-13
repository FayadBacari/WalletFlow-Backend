using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Socle;

// Requêtes refusées avec un code stable : JSON illisible, chaque règle enfreinte, champ obligatoire absent.
public sealed class ValidationTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("{")]
    [InlineData("{\"nom\": 5, \"couleur\": \"#43A047\"}")]
    [InlineData("[1, 2]")]
    public async Task Un_json_illisible_ou_un_champ_du_mauvais_type_recoit_un_400_avec_code(string corps)
    {
        using var client = await environnement.UtilisateurPretAsync();
        using var reponse = await client.PostAsync("/v1/categories", new StringContent(corps, Encoding.UTF8, "application/json"), _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await reponse.CodeErreurAsync()).ShouldBe("requete-illisible");
    }

    [Theory]
    [InlineData("/v1/connexions", "{\"codeBanque\": \"\"}", "code-banque-invalide")]
    [InlineData("/v1/connexions", "{\"codeBanque\": \"Majuscules\"}", "code-banque-invalide")]
    [InlineData("/v1/me/cgu", "{\"version\": \"\"}", "version-invalide")]
    [InlineData("/v1/me/cgu", "{\"version\": \"123456789012345678901\"}", "version-invalide")]
    public async Task Chaque_regle_enfreinte_renvoie_son_code_et_son_message(string chemin, string corps, string code)
    {
        using var client = await environnement.UtilisateurPretAsync();
        using var reponse = await client.PostAsync(chemin, new StringContent(corps, Encoding.UTF8, "application/json"), _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var probleme = await reponse.Content.ReadFromJsonAsync<JsonElement>(_annulation);
        probleme.GetProperty("code").GetString().ShouldBe(code);
        probleme.GetProperty("errors").EnumerateObject().SelectMany(e => e.Value.EnumerateArray()).Select(m => m.GetString())
            .ShouldAllBe(m => m != null && !m.Contains('\'', StringComparison.Ordinal));
    }

    [Fact]
    public async Task Un_champ_obligatoire_absent_est_refuse_au_lieu_de_prendre_sa_valeur_par_defaut()
    {
        using var client = await environnement.UtilisateurPretAsync();
        using (var preferences = await client.PutAsJsonAsync("/v1/me/preferences", new { }, _annulation))
        {
            preferences.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await preferences.CodeErreurAsync()).ShouldBe("alertes-email-requis");
        }

        (await client.GetFromJsonAsync<JsonElement>("/v1/me", _annulation)).GetProperty("alertesEmail").GetBoolean().ShouldBeTrue();

        using var choix = await client.PutAsJsonAsync($"/v1/paiements/{Guid.NewGuid()}/categorie", new { }, _annulation);
        choix.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var probleme = await choix.Content.ReadFromJsonAsync<JsonElement>(_annulation);
        probleme.GetProperty("codes").EnumerateArray().Select(c => c.GetString())
            .ShouldBe(["categorie-requise", "appliquer-aux-similaires-requis"], ignoreOrder: true);
    }
}
