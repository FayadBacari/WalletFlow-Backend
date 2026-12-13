using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.Notifications.Application.Cas;

namespace WalletFlow.Notifications.Infrastructure.Http;

// Points d'entrée des alertes.
public static class PointsEntreeNotifications
{
    // Déclare les routes du module.
    public static void Mapper(IEndpointRouteBuilder routes)
    {
        var alertes = routes.MapGroup("/v1/alertes").WithTags("Alertes");
        alertes.MapGet(string.Empty, ListerAsync);
        alertes.MapPut("/{id:guid}/lue", async (Guid id, GestionAlertes cas, CancellationToken a) => (await cas.MarquerLueAsync(id, a)).EnHttp(TypedResults.NoContent));
        alertes.MapDelete("/{id:guid}", async (Guid id, GestionAlertes cas, CancellationToken a) => (await cas.SupprimerAsync(id, a)).EnHttp(TypedResults.NoContent));
    }

    // GET /v1/alertes : des plus récentes aux plus anciennes, par curseur ; nonLues=true pour les seules non lues.
    private static async Task<Results<Ok<PageAlertesDto>, ProblemHttpResult>> ListerAsync(
        [FromQuery] bool? nonLues,
        [FromQuery] string? apres,
        [FromQuery] int? taille,
        GestionAlertes cas,
        CancellationToken annulation) =>
        (await cas.ListerAsync(new FiltreAlertes(nonLues ?? false, apres, taille), annulation)).EnHttp(p => TypedResults.Ok(p));
}
