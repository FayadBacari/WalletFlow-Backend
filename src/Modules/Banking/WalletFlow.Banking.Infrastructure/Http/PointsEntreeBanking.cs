using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using WalletFlow.Banking.Application.Cas;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;

namespace WalletFlow.Banking.Infrastructure.Http;

// Points d'entrée des connexions bancaires (/v1/connexions, /v1/comptes) et des callbacks Salt Edge.
public static class PointsEntreeBanking
{
    // Déclare les routes du module.
    public static void Mapper(IEndpointRouteBuilder routes)
    {
        var connexions = routes.MapGroup("/v1/connexions").WithTags("Connexions bancaires");
        connexions.MapGet(string.Empty, ListerAsync);
        connexions.MapPost(string.Empty, OuvrirAsync)
            .AvecValidation<OuvrirConnexionRequete>()
            .RequireRateLimiting(LimitesDebit.Couteuse);
        connexions.MapPost("/{id:guid}/actualisation", ActualiserAsync).Produces(StatusCodes.Status202Accepted).RequireRateLimiting(LimitesDebit.Couteuse);
        connexions.MapPost("/{id:guid}/renouvellement", RenouvelerAsync).RequireRateLimiting(LimitesDebit.Couteuse);
        connexions.MapDelete("/{id:guid}", SupprimerAsync);

        routes.MapGet("/v1/comptes", ListerComptesAsync).WithTags("Connexions bancaires");

        CallbacksSaltEdge.Mapper(routes);
    }

    // GET /v1/connexions : connexions et comptes (RG-CNX-06, RG-CNX-10).
    private static async Task<Ok<IReadOnlyList<ConnexionDto>>> ListerAsync(GestionConnexions cas, CancellationToken annulation) =>
        TypedResults.Ok(await cas.ListerAsync(annulation));

    // GET /v1/comptes : tous les comptes (RG-STA-06).
    private static async Task<Ok<IReadOnlyList<CompteDto>>> ListerComptesAsync(GestionConnexions cas, CancellationToken annulation) =>
        TypedResults.Ok(await cas.ListerComptesAsync(annulation));

    // POST /v1/connexions : écran du fournisseur pour connecter une banque (RG-CNX-01, RG-CNX-03, RG-CNX-05).
    private static async Task<Results<Ok<SessionConnexionDto>, ProblemHttpResult>> OuvrirAsync(OuvrirConnexionRequete requete, GestionConnexions cas, IUtilisateurCourant utilisateur, JournalSecurite journal, CancellationToken annulation)
    {
        var resultat = await cas.OuvrirAsync(requete, annulation);
        if (string.Equals(resultat.Erreur?.Code, "limite-connexions", StringComparison.Ordinal))
        {
            journal.LimiteAtteinte(utilisateur.Id.Valeur, "limite-connexions");
        }

        return resultat.EnHttp(s => TypedResults.Ok(s));
    }

    // POST /v1/connexions/{id}/actualisation : actualisation à la demande (RG-SYN-03).
    private static async Task<Results<StatusCodeHttpResult, ProblemHttpResult>> ActualiserAsync(Guid id, GestionConnexions cas, CancellationToken annulation) =>
        (await cas.ActualiserAsync(id, annulation)).EnHttp(() => TypedResults.StatusCode(StatusCodes.Status202Accepted));

    // POST /v1/connexions/{id}/renouvellement : écran du nouveau consentement (RG-CNX-08). Le renouvellement
    // effectif est journalisé par la synchronisation qui le constate.
    private static async Task<Results<Ok<SessionConnexionDto>, ProblemHttpResult>> RenouvelerAsync(Guid id, GestionConnexions cas, CancellationToken annulation) =>
        (await cas.RenouvelerAsync(id, annulation)).EnHttp(s => TypedResults.Ok(s));

    // DELETE /v1/connexions/{id} : suppression, consentement révoqué (RG-CNX-09).
    private static async Task<Results<NoContent, ProblemHttpResult>> SupprimerAsync(Guid id, GestionConnexions cas, IUtilisateurCourant utilisateur, JournalSecurite journal, CancellationToken annulation)
    {
        var resultat = await cas.SupprimerAsync(id, annulation);
        if (resultat.EstSucces)
        {
            journal.ConnexionSupprimee(utilisateur.Id.Valeur, id);
        }

        return resultat.EnHttp(TypedResults.NoContent);
    }
}
