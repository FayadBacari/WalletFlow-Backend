using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.Controllers;

// Désactivation de la double authentification d'un compte Keycloak (GR Auth). L'activation se fait chez Keycloak, par sa page
// ouverte avec kc_action ; la désactivation passe par ici, car Keycloak seul garderait les codes de secours. La route demande un
// jeton de Keycloak, que [Authorize] redit, comme toute route (voir Program.cs).
[ApiController]
[Route("api/account/two-factor")]
[Authorize]
[RouteLimit(RateLimitingConfiguration.TwoFactorSettingsPolicy)]
public class KeycloakTwoFactorController : ControllerBase
{
    public const string DeactivatedMessage = "La double authentification est désactivée.";

    private readonly KeycloakTwoFactorRemovalService removalService;

    // Reçoit le cas d'utilisation de la désactivation.
    public KeycloakTwoFactorController(KeycloakTwoFactorRemovalService removalService)
    {
        this.removalService = removalService;
    }

    // DELETE api/account/two-factor : retire l'application d'authentification et les codes de secours. L'identité se confirme par
    // une connexion à Keycloak de moins de 5 minutes, comme pour l'export : l'application ouvre d'abord la page de connexion avec
    // max_age=0, puis appelle cette route avec le nouveau jeton.
    [HttpDelete]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Description = OpenApiConfiguration.IdentityServiceUnavailableDescription)]
    public async Task<IActionResult> Remove(CancellationToken cancellationToken = default)
    {
        var loginAt = KeycloakTokenChecks.ReadAuthenticationTime(User);
        if (loginAt == null)
        {
            return this.AnswerReauthenticationRequired();
        }

        var result = await removalService.RemoveAsync(ProfileClaims.ReadUserId(User), loginAt.Value, HttpContext.Connection.RemoteIpAddress, cancellationToken);

        return result switch
        {
            KeycloakTwoFactorRemovalResult.Removed => Ok(new MessageResponse(DeactivatedMessage)),
            KeycloakTwoFactorRemovalResult.ReauthenticationRequired => this.AnswerReauthenticationRequired(),
            KeycloakTwoFactorRemovalResult.TwoFactorNotEnabled => Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.TwoFactorNotEnabled),
            KeycloakTwoFactorRemovalResult.NotSaved => Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.AccountChangedMeanwhile),
            _ => Problem(statusCode: StatusCodes.Status401Unauthorized, title: WalletFlowAuthentication.LoginRequiredMessage)
        };
    }
}
