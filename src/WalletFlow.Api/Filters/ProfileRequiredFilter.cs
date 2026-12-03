using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Contracts;

namespace WalletFlow.Api.Filters;

// Refuse (403) toute route qui demande un utilisateur à un compte Keycloak sans profil WalletFlow, avec la clé
// « profileRequired » : l'application montre alors les CGU, puis crée le profil (POST api/account/profile, GR Auth). Seule cette
// création, marquée [AllowWithoutProfile], et les routes publiques passent. Ainsi, aucune action ne lit l'identifiant d'un
// profil qui n'existe pas.
public class ProfileRequiredFilter : IAuthorizationFilter
{
    // Rang du filtre : après la règle commune [Authorize], qui refuse déjà une requête anonyme (401), et avant
    // InstallationRequiredFilter et AdministratorOnlyFilter, qui lisent l'identifiant du profil.
    public const int OrderOfProfileCheck = 900;

    private readonly ProblemDetailsFactory problemDetailsFactory;

    // Reçoit le format des erreurs.
    public ProfileRequiredFilter(ProblemDetailsFactory problemDetailsFactory)
    {
        this.problemDetailsFactory = problemDetailsFactory;
    }

    // Laisse passer une requête sans jeton, que [Authorize] refusera, un jeton relié à son profil, une route publique ou la création
    // du profil (nom imposé par le framework).
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true || user.HasClaim(claim => claim.Type == ClaimTypes.NameIdentifier))
        {
            return;
        }

        var metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || metadata.OfType<AllowWithoutProfileAttribute>().Any())
        {
            return;
        }

        var errors = new ModelStateDictionary();
        errors.AddModelError(ErrorMessages.ProfileRequiredKey, ErrorMessages.ProfileRequired);
        var problem = problemDetailsFactory.CreateValidationProblemDetails(
            context.HttpContext, errors, StatusCodes.Status403Forbidden, ErrorMessages.ProfileRequired);

        context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
