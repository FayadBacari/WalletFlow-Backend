using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.Controllers;

// L'installation de l'application mobile, pour l'alerte « nouvel appareil » (GR Notifications, stratégie §5.8). L'application
// tire au hasard l'identifiant de son installation, le garde, et l'envoie dans l'en-tête X-Installation-Id de chaque requête.
// Elle l'enregistre ici à chaque ouverture et après chaque connexion. La route demande un jeton de Keycloak, que [Authorize]
// redit, comme toute route (voir Program.cs).
[ApiController]
[Route("api/devices")]
[Authorize]
public class InstallationController : ControllerBase
{
    private readonly InstallationRegistrationService registrationService;

    // Reçoit le cas d'utilisation de l'enregistrement.
    public InstallationController(InstallationRegistrationService registrationService)
    {
        this.registrationService = registrationService;
    }

    // PUT api/devices/{installationId} : enregistre l'installation pour le compte, ou note qu'elle sert encore. Une installation
    // inconnue envoie l'alerte « nouvel appareil », sauf la toute première du compte.
    [HttpPut("{installationId}")]
    [AllowWithoutInstallation]
    [RouteLimit(RateLimitingConfiguration.InstallationPolicy)]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register(string installationId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(installationId, "D", out var id) || id == Guid.Empty)
        {
            ModelState.AddModelError(nameof(installationId), ErrorMessages.InstallationIdInvalid);
            return ValidationProblem();
        }

        if (!await registrationService.RegisterAsync(ProfileClaims.ReadUserId(User), id, cancellationToken))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.AccountChangedMeanwhile);
        }

        return NoContent();
    }
}
