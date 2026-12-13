using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace WalletFlow.Api.Socle;

// Contrat OpenAPI de l'API : jeton Keycloak exigé, et format commun des erreurs (ProblemDetails, RFC 9457,
// avec le code stable de l'erreur). Les réponses de succès viennent des types de retour des points d'entrée.
public static class ContratOpenApi
{
    private const string Jeton = "Bearer";
    private const string Probleme = "Probleme";

    // Ajoute au document le schéma d'authentification et le schéma des erreurs, et les attache à chaque opération.
    public static void Configurer(OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "WalletFlow";
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>(StringComparer.Ordinal);
            document.Components.SecuritySchemes[Jeton] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "Jeton d'accès Keycloak du realm WalletFlow (flux Authorization Code + PKCE).",
            };
            document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal);
            document.Components.Schemas[Probleme] = SchemaProbleme();
            return Task.CompletedTask;
        });

        options.AddOperationTransformer((operation, contexte, _) =>
        {
            operation.Responses ??= new OpenApiResponses();
            var anonyme = contexte.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any();
            if (!anonyme)
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Jeton, contexte.Document)] = [] });
                operation.Responses["401"] = new OpenApiResponse { Description = "Jeton absent, invalide ou expiré." };
            }

            operation.Responses["default"] = new OpenApiResponse
            {
                Description = "Erreur : refus métier (400, 403, 404, 409), limite de débit (429) ou panne (500, 503).",
                Content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal)
                {
                    ["application/problem+json"] = new() { Schema = new OpenApiSchemaReference(Probleme, contexte.Document) },
                },
            };
            return Task.CompletedTask;
        });
    }

    // Erreur au format ProblemDetails, avec le code stable que le client peut tester.
    private static OpenApiSchema SchemaProbleme() => new()
    {
        Type = JsonSchemaType.Object,
        Description = "Erreur au format ProblemDetails (RFC 9457).",
        Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
        {
            ["type"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "urn:walletflow:erreur:{code}" },
            ["title"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Message pour l'utilisateur." },
            ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" },
            ["code"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Code stable de l'erreur, par exemple taille-invalide." },
            ["traceId"] = new OpenApiSchema { Type = JsonSchemaType.String },
        },
    };
}
