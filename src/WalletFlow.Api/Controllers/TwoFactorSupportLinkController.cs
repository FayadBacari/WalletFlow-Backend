using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.TwoFactorAuthentication;

namespace WalletFlow.Api.Controllers;

// Le lien du support qui désactive la double authentification (GR Auth, SS §2). Il s'ouvre depuis la boîte mail, sans jeton de
// Keycloak : cette route n'a donc pas besoin d'être connecté (SS §6). Le mot de passe, vérifié par Keycloak, y prouve le compte.
[ApiController]
[Route("api/account")]
[AllowAnonymous]
public class TwoFactorSupportLinkController : ControllerBase
{
    public const string TwoFactorDisabledMessage =
        "La double authentification est désactivée, et toutes tes sessions sont fermées. Connecte-toi avec ton mot de passe, puis réactive-la.";

    private readonly KeycloakTwoFactorLinkService linkService;

    // Reçoit le cas d'utilisation du lien.
    public TwoFactorSupportLinkController(KeycloakTwoFactorLinkService linkService)
    {
        this.linkService = linkService;
    }

    // POST api/account/disable-two-factor : le jeton du lien et le mot de passe désactivent la double authentification.
    [HttpPost("disable-two-factor")]
    [RouteLimit(RateLimitingConfiguration.TwoFactorSupportLinkPolicy)]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Description = OpenApiConfiguration.IdentityServiceUnavailableDescription)]
    public async Task<IActionResult> DisableTwoFactor(DisableTwoFactorRequest request, CancellationToken cancellationToken = default)
    {
        // Le mot de passe est vérifié par Keycloak.
        var result = await linkService.DeactivateAsync(request.Token, request.Password, HttpContext.Connection.RemoteIpAddress, cancellationToken);

        if (result is TwoFactorSupportLinkResult.Deactivated)
        {
            return Ok(new MessageResponse(TwoFactorDisabledMessage));
        }

        if (result is TwoFactorSupportLinkResult.WrongPassword)
        {
            ModelState.AddModelError(nameof(DisableTwoFactorRequest.Password), ErrorMessages.WrongCurrentPassword);
            return ValidationProblem();
        }

        var tokenError = result switch
        {
            TwoFactorSupportLinkResult.LinkCancelled => ErrorMessages.TwoFactorLinkCancelled,
            TwoFactorSupportLinkResult.PasswordChangedRecently => ErrorMessages.TwoFactorLinkAfterPasswordChange,
            _ => ErrorMessages.TwoFactorLinkNoLongerValid
        };

        ModelState.AddModelError(nameof(DisableTwoFactorRequest.Token), tokenError);
        return ValidationProblem();
    }
}
