using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.Controllers;

// Les passkeys d'un compte Keycloak (GR Auth). L'ajout se fait chez Keycloak, par sa page ouverte avec kc_action ; la liste et le
// retrait passent par ici, car l'action delete_credential de Keycloak, coupée, retirait aussi l'application d'authentification
// seule. La route demande un jeton de Keycloak, que [Authorize] redit, comme toute route (voir Program.cs).
[ApiController]
[Route("api/account/passkeys")]
[Authorize]
public class KeycloakPasskeysController : ControllerBase
{
    public const string RemovedMessage = "La passkey est retirée.";

    private readonly KeycloakPasskeyService passkeyService;

    // Reçoit le cas d'utilisation des passkeys.
    public KeycloakPasskeysController(KeycloakPasskeyService passkeyService)
    {
        this.passkeyService = passkeyService;
    }

    // GET api/account/passkeys : les passkeys du compte, de la plus ancienne à la plus récente, lues chez Keycloak.
    [HttpGet]
    [ProducesResponseType<List<PasskeyResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Description = OpenApiConfiguration.IdentityServiceUnavailableDescription)]
    public async Task<IActionResult> List(CancellationToken cancellationToken = default)
    {
        var passkeys = await passkeyService.ListAsync(ProfileClaims.ReadUserId(User), cancellationToken);
        if (passkeys == null)
        {
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: WalletFlowAuthentication.LoginRequiredMessage);
        }

        return Ok(passkeys.Select(passkey => new PasskeyResponse(passkey.Id, passkey.Label, passkey.CreatedAt)).ToList());
    }

    // DELETE api/account/passkeys/{passkeyId} : retire cette passkey. L'identité se confirme par une connexion à Keycloak de moins
    // de 5 minutes, comme pour la désactivation de la double authentification : l'application ouvre d'abord la page de connexion
    // avec max_age=0, puis appelle cette route avec le nouveau jeton. Une passkey inconnue, d'un autre compte, ou l'identifiant
    // d'un autre moyen de connexion répondent 404, comme une adresse inconnue.
    [HttpDelete("{passkeyId:guid}")]
    [RouteLimit(RateLimitingConfiguration.SignInMethodsPolicy)]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Description = OpenApiConfiguration.IdentityServiceUnavailableDescription)]
    public async Task<IActionResult> Remove(Guid passkeyId, CancellationToken cancellationToken = default)
    {
        var loginAt = KeycloakTokenChecks.ReadAuthenticationTime(User);
        if (loginAt == null)
        {
            return this.AnswerReauthenticationRequired();
        }

        var result = await passkeyService.RemoveAsync(
            ProfileClaims.ReadUserId(User), passkeyId, loginAt.Value, HttpContext.Connection.RemoteIpAddress, cancellationToken);

        return result switch
        {
            KeycloakPasskeyRemovalResult.Removed => Ok(new MessageResponse(RemovedMessage)),
            KeycloakPasskeyRemovalResult.ReauthenticationRequired => this.AnswerReauthenticationRequired(),
            KeycloakPasskeyRemovalResult.NotFound => Problem(statusCode: StatusCodes.Status404NotFound),
            _ => Problem(statusCode: StatusCodes.Status401Unauthorized, title: WalletFlowAuthentication.LoginRequiredMessage)
        };
    }
}
