using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace WalletFlow.BuildingBlocks.Infrastructure.Http;

// Valide le corps d'une requête avec FluentValidation avant d'appeler le point d'entrée (§7).
public sealed class FiltreValidation<T>(IValidator<T> validateur) : IEndpointFilter
    where T : class
{
    // Refuse la requête avec la liste des champs invalides et les codes stables des règles enfreintes
    // (le premier dans « code », comme les autres erreurs), ou laisse passer.
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var argument = context.Arguments.OfType<T>().FirstOrDefault();
        if (argument is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Requête invalide.",
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = "requete-invalide" });
        }

        var resultat = await validateur.ValidateAsync(argument, context.HttpContext.RequestAborted);
        if (resultat.IsValid)
        {
            return await next(context);
        }

        var codes = resultat.Errors.Select(e => e.ErrorCode).Distinct(StringComparer.Ordinal).ToList();
        return TypedResults.ValidationProblem(
            resultat.ToDictionary(),
            title: "Requête invalide.",
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = codes[0], ["codes"] = codes });
    }
}

// Raccourci d'enregistrement du filtre de validation.
public static class ExtensionsValidation
{
    // Ajoute la validation du corps de type T au point d'entrée.
    public static RouteHandlerBuilder AvecValidation<T>(this RouteHandlerBuilder point)
        where T : class => point.AddEndpointFilter<FiltreValidation<T>>();
}
