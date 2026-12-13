using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Securite;

// Un utilisateur n'atteint jamais les données d'un autre, par aucune route : chaque route à identifiant est
// appelée avec chacun des identifiants d'un autre utilisateur, corps valides à l'appui, et rien ne doit répondre
// autre chose que 404 ni changer ses données.
public sealed class IsolationTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly DonneesUtilisateur _donnees = new(environnement);

    [Fact]
    public async Task Aucune_route_ne_donne_acces_aux_donnees_d_un_autre_utilisateur()
    {
        var a = await _donnees.RemplirAsync();
        var avant = await ExportSansProfilAsync(a.Import.Client);
        var identifiants = new[] { a.IdUtilisateur, a.IdConnexion, a.IdCompte, a.IdPaiement, a.IdCategorie, a.IdRegle, a.IdAbonnement, a.IdAlerte };

        var routes = environnement.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(r => r.RoutePattern.Parameters.Any(p => p.Name == "id"))
            .SelectMany(r => (r.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Methode: m, Modele: r.RoutePattern.RawText!)))
            .ToList();
        routes.Count.ShouldBeGreaterThanOrEqualTo(14);

        // Un pirate neuf par route : les limites de débit par utilisateur ne répondent jamais à la place du 404.
        var fuites = new List<string>();
        foreach (var (methode, modele) in routes)
        {
            using var pirate = await environnement.UtilisateurPretAsync();
            var contenu = await CorpsValideAsync(pirate, methode, modele);
            if (contenu is null && methode is "PUT" or "POST" && !modele.EndsWith("/lue", StringComparison.Ordinal) && !modele.Contains("/connexions/", StringComparison.Ordinal))
            {
                fuites.Add($"{methode} {modele} : corps valide inconnu, à ajouter au test");
                continue;
            }

            foreach (var id in identifiants)
            {
                using var requete = new HttpRequestMessage(new HttpMethod(methode), modele.Replace("{id:guid}", id.ToString(), StringComparison.Ordinal));
                if (contenu is not null)
                {
                    requete.Content = new StringContent(JsonSerializer.Serialize(contenu, Outils.Json), Encoding.UTF8, "application/json");
                }

                using var reponse = await pirate.SendAsync(requete, _annulation);
                if (reponse.StatusCode != HttpStatusCode.NotFound)
                {
                    fuites.Add($"{methode} {modele} avec {id} : {(int)reponse.StatusCode}");
                }
            }
        }

        fuites.ShouldBeEmpty();
        using var curieux = await environnement.UtilisateurPretAsync();
        (await curieux.GetFromJsonAsync<JsonElement>($"/v1/paiements?comptes={a.IdCompte}", _annulation)).GetProperty("elements").GetArrayLength().ShouldBe(0);
        (await curieux.GetAsync($"/v1/paiements?categorie={a.IdCategorie}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await curieux.GetAsync($"/v1/paiements?categorie={Guid.NewGuid()}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await curieux.GetFromJsonAsync<JsonElement>($"/v1/statistiques/repartition?comptes={a.IdCompte}", _annulation)).GetProperty("total").GetDecimal().ShouldBe(0m);
        var apres = await ExportSansProfilAsync(a.Import.Client);
        apres.Keys.ShouldBe(avant.Keys);
        foreach (var (section, contenu) in avant)
        {
            apres[section].ShouldBe(contenu, section);
        }
    }

    // Corps valide pour le pirate des routes qui en exigent un ; null pour les autres.
    private async Task<object?> CorpsValideAsync(HttpClient pirate, string methode, string modele)
    {
        switch ($"{methode} {modele}")
        {
            case "PUT /v1/categories/{id:guid}":
                return new { nom = "Volée", couleur = "#1E88E5" };
            case "PUT /v1/abonnements/{id:guid}":
                return new { nom = "Volé", decision = "Confirme", alertesPrix = true };
            case "PUT /v1/paiements/{id:guid}/categorie":
                var categories = await pirate.GetFromJsonAsync<JsonElement>("/v1/categories", _annulation);
                var courses = categories.EnumerateArray().First(c => c.GetProperty("codeSysteme").GetString() == "courses").GetProperty("id").GetGuid();
                return new { idCategorie = courses, appliquerAuxSimilaires = false };
            default:
                return null;
        }
    }

    // Export de l'utilisateur par section, sans le profil ni la date de l'export, qui bougent à chaque appel.
    private async Task<Dictionary<string, string>> ExportSansProfilAsync(HttpClient client)
    {
        var export = await client.GetFromJsonAsync<JsonElement>("/v1/me/export", _annulation);
        return export.EnumerateObject().Where(p => p.Name is not ("profil" or "exporte_le")).ToDictionary(p => p.Name, p => p.Value.GetRawText(), StringComparer.Ordinal);
    }
}
