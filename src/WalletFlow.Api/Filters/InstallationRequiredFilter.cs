using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Contracts;

namespace WalletFlow.Api.Filters;

// Refuse (403) toute route qui demande un utilisateur à un compte Keycloak dont l'installation n'est pas enregistrée, avec la clé
// « installationRequired » : l'application enregistre alors son installation (PUT api/devices/{installationId}), puis refait la
// demande. Ainsi, même un appel à l'API sans l'application, avec un mot de passe volé, envoie l'alerte « nouvel appareil »
// (GR Notifications). Passent seulement : les routes publiques, la création du profil et l'enregistrement de l'installation.
public class InstallationRequiredFilter : IAuthorizationFilter
{
    // Rang du filtre : juste après ProfileRequiredFilter, qui refuse d'abord un compte sans profil, et avant AdministratorOnlyFilter.
    public const int OrderAfterProfileCheck = ProfileRequiredFilter.OrderOfProfileCheck + 1;

    private readonly ProblemDetailsFactory problemDetailsFactory;

    // Reçoit le format des erreurs.
    public InstallationRequiredFilter(ProblemDetailsFactory problemDetailsFactory)
    {
        this.problemDetailsFactory = problemDetailsFactory;
    }

    // Laisse passer une requête anonyme (refusée par [Authorize]), un jeton dont l'installation est connue, une route publique, la
    // création du profil ou l'enregistrement de l'installation (nom imposé par le framework).
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true
            || !user.HasClaim(claim => claim.Type == ClaimTypes.NameIdentifier)
            || user.HasClaim(claim => claim.Type == WalletFlowAuthentication.KnownInstallationClaim))
        {
            return;
        }

        var metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any()
            || metadata.OfType<AllowWithoutProfileAttribute>().Any()
            || metadata.OfType<AllowWithoutInstallationAttribute>().Any())
        {
            return;
        }

        var errors = new ModelStateDictionary();
        errors.AddModelError(ErrorMessages.InstallationRequiredKey, ErrorMessages.InstallationRequired);
        var problem = problemDetailsFactory.CreateValidationProblemDetails(
            context.HttpContext, errors, StatusCodes.Status403Forbidden, ErrorMessages.InstallationRequired);

        context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
