using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using WalletFlow.Api.Contracts;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.Filters;

// Transforme une panne de Keycloak en réponse « service indisponible » (503) : la demande n'a rien changé chez Keycloak, et peut
// être refaite plus tard. Le message ne dit rien de plus, et la panne est notée au journal technique, sans adresse ni secret.
public class KeycloakUnavailableExceptionFilter : IExceptionFilter
{
    private readonly ProblemDetailsFactory problemDetailsFactory;
    private readonly ILogger<KeycloakUnavailableExceptionFilter> logger;

    // Reçoit la fabrique des réponses d'erreur et le journal technique.
    public KeycloakUnavailableExceptionFilter(ProblemDetailsFactory problemDetailsFactory, ILogger<KeycloakUnavailableExceptionFilter> logger)
    {
        this.problemDetailsFactory = problemDetailsFactory;
        this.logger = logger;
    }

    // Appelée par ASP.NET Core quand une action lève une exception (nom imposé par le framework). Toute autre exception continue
    // son chemin.
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not KeycloakUnavailableException exception)
        {
            return;
        }

        logger.LogWarning(exception, "Keycloak n'a pas répondu à une demande de l'API.");
        context.Result = CreateAnswer(context.HttpContext, problemDetailsFactory);
        context.ExceptionHandled = true;
    }

    // Donne la réponse 503, au même format que les autres erreurs.
    public static ObjectResult CreateAnswer(HttpContext httpContext, ProblemDetailsFactory problemDetailsFactory)
    {
        var problemDetails = problemDetailsFactory.CreateProblemDetails(
            httpContext,
            StatusCodes.Status503ServiceUnavailable,
            ErrorMessages.IdentityServiceUnavailable);

        return new ObjectResult(problemDetails)
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable,
            ContentTypes = { "application/problem+json" }
        };
    }
}
