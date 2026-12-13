using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Contrat;

// Le contrat OpenAPI de l'API ne change jamais sans qu'on le voie : il est comparé à l'instantané versionné
// openapi-v1.json. En cas d'écart, le document produit est écrit à côté (openapi-v1.recu.json) : le relire,
// puis le renommer en openapi-v1.json si le changement est voulu.
public sealed class ContratApiTests(EnvironnementTests environnement)
{
    [Fact]
    public async Task Le_contrat_openapi_est_celui_de_l_instantane()
    {
        var document = await environnement.Api.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1")
            .GetOpenApiDocumentAsync(TestContext.Current.CancellationToken);
        var produit = (await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
        var dossier = Path.Combine(Outils.DossierDepot(), "tests", "WalletFlow.IntegrationTests", "Contrat");
        var instantane = Path.Combine(dossier, "openapi-v1.json");
        var recu = Path.Combine(dossier, "openapi-v1.recu.json");

        var attendu = File.Exists(instantane) ? (await File.ReadAllTextAsync(instantane, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n") : null;
        if (attendu != produit)
        {
            await File.WriteAllTextAsync(recu, produit, TestContext.Current.CancellationToken);
        }
        else if (File.Exists(recu))
        {
            File.Delete(recu);
        }

        produit.ShouldBe(attendu, $"Le contrat OpenAPI a changé : comparer {recu} à {instantane}, puis remplacer l'instantané si le changement est voulu.");
    }
}
