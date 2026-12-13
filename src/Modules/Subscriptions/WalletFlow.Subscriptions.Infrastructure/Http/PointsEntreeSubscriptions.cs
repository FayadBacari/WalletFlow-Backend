using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.Subscriptions.Application.Cas;

namespace WalletFlow.Subscriptions.Infrastructure.Http;

// Points d'entrée des abonnements.
public static class PointsEntreeSubscriptions
{
    // Déclare les routes du module.
    public static void Mapper(IEndpointRouteBuilder routes)
    {
        var abonnements = routes.MapGroup("/v1/abonnements").WithTags("Abonnements");
        abonnements.MapGet(string.Empty, async (GestionAbonnements cas, CancellationToken a) => TypedResults.Ok(await cas.ListerAsync(a)));
        abonnements.MapGet("/{id:guid}", async (Guid id, GestionAbonnements cas, CancellationToken a) => (await cas.LireAsync(id, a)).EnHttp(d => TypedResults.Ok(d)));
        abonnements.MapPut("/{id:guid}", ModifierAsync).AvecValidation<AbonnementRequete>();
    }

    // PUT /v1/abonnements/{id} : nom, décision et alertes de hausse de prix (RG-ABO-04, RG-ABO-05, RG-ALE-04).
    private static async Task<Results<Ok<AbonnementDto>, ProblemHttpResult>> ModifierAsync(Guid id, AbonnementRequete requete, GestionAbonnements cas, CancellationToken annulation) =>
        (await cas.ModifierAsync(id, requete, annulation)).EnHttp(a => TypedResults.Ok(a));
}
