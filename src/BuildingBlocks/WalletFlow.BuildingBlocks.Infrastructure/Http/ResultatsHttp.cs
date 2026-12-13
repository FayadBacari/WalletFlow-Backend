using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using WalletFlow.BuildingBlocks.Resultats;

namespace WalletFlow.BuildingBlocks.Infrastructure.Http;

// Traduction des résultats métier en réponses HTTP ; les erreurs suivent ProblemDetails (RFC 9457).
public static class ResultatsHttp
{
    // Réponse d'un résultat sans valeur ; le type de la réponse de succès entre dans le contrat OpenAPI.
    public static Results<TSucces, ProblemHttpResult> EnHttp<TSucces>(this Resultat resultat, Func<TSucces> succes)
        where TSucces : IResult =>
        resultat.EstSucces ? succes() : Probleme(resultat.Erreur!);

    // Réponse d'un résultat avec valeur ; le type de la réponse de succès entre dans le contrat OpenAPI.
    public static Results<TSucces, ProblemHttpResult> EnHttp<T, TSucces>(this Resultat<T> resultat, Func<T, TSucces> succes)
        where TSucces : IResult =>
        resultat.EstSucces ? succes(resultat.Valeur) : Probleme(resultat.Erreur!);

    // Problème HTTP correspondant à une erreur métier : code stable, message pour l'utilisateur, aucun détail technique.
    public static ProblemHttpResult Probleme(Erreur erreur)
    {
        var statut = erreur.Nature switch
        {
            NatureErreur.Validation => StatusCodes.Status400BadRequest,
            NatureErreur.Introuvable => StatusCodes.Status404NotFound,
            NatureErreur.Conflit => StatusCodes.Status409Conflict,
            NatureErreur.Interdit => StatusCodes.Status403Forbidden,
            NatureErreur.Indisponible => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError,
        };
        var extensions = new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = erreur.Code };
        foreach (var (cle, valeur) in erreur.Details)
        {
            extensions[cle] = valeur;
        }

        return TypedResults.Problem(
            statusCode: statut,
            title: erreur.Message,
            type: "urn:walletflow:erreur:" + erreur.Code,
            extensions: extensions);
    }
}
