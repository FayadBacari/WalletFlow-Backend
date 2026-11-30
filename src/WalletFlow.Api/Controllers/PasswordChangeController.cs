using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.AccountSettings;

namespace WalletFlow.Api.Controllers;

// Changement du mot de passe par l'utilisateur connecté (GR Compte, SS §2 et §3).
// Cette route demande une session, que [Authorize] redit, et le jeton anti-CSRF, comme toute route (voir Program.cs).
[ApiController]
[Route("api/account")]
[Authorize]
public class PasswordChangeController : ControllerBase
{
    public const string PasswordChangedMessage = "Ton mot de passe est changé. Tes autres appareils sont déconnectés.";

    private readonly PasswordChangeService passwordChangeService;

    // Reçoit le cas d'utilisation du changement de mot de passe.
    public PasswordChangeController(PasswordChangeService passwordChangeService)
    {
        this.passwordChangeService = passwordChangeService;
    }

    // POST api/account/password : le mot de passe actuel, et le code si la double authentification est activée, changent le mot de passe.
    [HttpPost("password")]
    [RouteLimit(RateLimitingConfiguration.PasswordChangePolicy)]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Description = OpenApiConfiguration.ServerBusyDescription)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        var result = await passwordChangeService.ChangeAsync(new PasswordChangeAttempt
        {
            UserId = SessionClaims.ReadUserId(User),
            CurrentPassword = request.CurrentPassword,
            NewPassword = request.NewPassword,
            Code = request.Code,
            IpAddress = HttpContext.Connection.RemoteIpAddress
        },
        cancellationToken);

        if (result is PasswordChangeResult.Changed changed)
        {
            // La session en cours continue avec son nouvel identifiant : une copie volée de l'ancien cookie ne sert plus (SS §3).
            Response.Cookies.Append(SessionCookiesConfiguration.SessionCookieName, changed.SessionToken, SessionCookiesConfiguration.CreateSessionCookieOptions());
            return Ok(new MessageResponse(PasswordChangedMessage));
        }

        if (result is PasswordChangeResult.TooManyPasswordChecks)
        {
            return this.AnswerTooManyRequests(RetryDelays.PasswordChecks);
        }

        if (result is PasswordChangeResult.NewPasswordBreaksRules)
        {
            ModelState.AddModelError(nameof(ChangePasswordRequest.NewPassword), ErrorMessages.PasswordBreaksRules);
            return ValidationProblem();
        }

        if (result is PasswordChangeResult.NewPasswordBreached)
        {
            ModelState.AddModelError(nameof(ChangePasswordRequest.NewPassword), ErrorMessages.BreachedPassword);
            return ValidationProblem();
        }

        if (result is PasswordChangeResult.WrongPassword)
        {
            ModelState.AddModelError(nameof(ChangePasswordRequest.CurrentPassword), ErrorMessages.WrongCurrentPassword);
            return ValidationProblem();
        }

        // Le même message pour les deux champs : l'erreur ne dit pas lequel est faux.
        ModelState.AddModelError(ApiErrorConfiguration.GeneralErrorsKey, ErrorMessages.WrongPasswordOrCode);
        return ValidationProblem();
    }
}
