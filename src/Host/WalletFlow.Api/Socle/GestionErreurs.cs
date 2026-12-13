using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Resultats;

namespace WalletFlow.Api.Socle;

// Refus de la base (limites, unicité, RLS) et services externes indisponibles traduits en ProblemDetails ; toute autre erreur reste une 500
// sans détail technique (§7). Les limites atteintes et les refus de droits vont au journal de sécurité (§9).
public sealed partial class GestionErreurs(JournalSecurite journal, ILogger<GestionErreurs> logger) : IExceptionHandler
{
    // Traite l'exception si c'est un refus attendu de la base.
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is BadHttpRequestException refusee)
        {
            await RequeteRefusee(refusee.StatusCode).ExecuteAsync(httpContext);
            return true;
        }

        var erreur = exception is ServiceExterneIndisponibleException
            ? Erreur.Indisponible("fournisseur-indisponible", "Le service bancaire ne répond pas. Réessayez dans quelques minutes.")
            : ErreursBase.Traduire(exception);
        if (erreur is null)
        {
            ErreurInattendue(logger, httpContext.Request.Method, httpContext.GetEndpoint()?.DisplayName, exception);
            return false;
        }

        var courant = httpContext.RequestServices.GetService<IUtilisateurCourant>();
        Guid? idUtilisateur = courant is { EstConnu: true } ? courant.Id.Valeur : null;
        if (erreur.Code.StartsWith("limite-", StringComparison.Ordinal))
        {
            journal.LimiteAtteinte(idUtilisateur, erreur.Code);
        }
        else if (erreur.Nature == NatureErreur.Interdit)
        {
            journal.AccesRefuse(idUtilisateur, "refus de la base");
        }

        await ResultatsHttp.Probleme(erreur).ExecuteAsync(httpContext);
        return true;
    }

    // Requête refusée avant le point d'entrée (JSON illisible, champ du mauvais type, corps trop grand) :
    // même forme et code stable que les autres erreurs, au lieu d'un 400 nu.
    private static ProblemHttpResult RequeteRefusee(int statut)
    {
        var (code, message) = statut == StatusCodes.Status413PayloadTooLarge
            ? ("requete-trop-grande", "La requête est trop grande.")
            : ("requete-illisible", "Le corps de la requête est illisible : vérifiez le JSON et le type de chaque champ.");
        return TypedResults.Problem(
            statusCode: statut,
            title: message,
            type: "urn:walletflow:erreur:" + code,
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code });
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Error, Message = "Erreur inattendue sur {Methode} {PointEntree}.")]
    private static partial void ErreurInattendue(ILogger logger, string methode, string? pointEntree, Exception exception);
}
