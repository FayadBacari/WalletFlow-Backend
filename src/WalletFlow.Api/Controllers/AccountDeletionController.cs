using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.AccountDeletion;
using WalletFlow.Domain.AccountsAndCategories;

namespace WalletFlow.Api.Controllers;

// Demande de suppression du compte par l'utilisateur connecté (GR Suppression, SS §2, §6 et §7).
// Cette route demande un jeton de Keycloak, que [Authorize] redit, comme toute route (voir Program.cs).
[ApiController]
[Route("api/account")]
[Authorize]
public class AccountDeletionController : ControllerBase
{
    public const string DeletionRequestedMessage =
        "La suppression de ton compte est demandée, et toutes tes sessions sont fermées. Pour changer d'avis, reconnecte-toi avant le jour de l'effacement.";

    private readonly AccountDeletionService deletionService;
    private readonly ILogger<AccountDeletionController> logger;

    // Reçoit le cas d'utilisation de la demande de suppression et le journal technique.
    public AccountDeletionController(AccountDeletionService deletionService, ILogger<AccountDeletionController> logger)
    {
        this.deletionService = deletionService;
        this.logger = logger;
    }

    // POST api/account/delete : demande la suppression du compte, avec un jeton né d'une connexion à Keycloak de moins de 5
    // minutes. Keycloak ferme ensuite toutes les sessions du compte. La réponse donne le jour de Paris où le compte sera effacé.
    [HttpPost("delete")]
    [RouteLimit(RateLimitingConfiguration.AccountDeletionPolicy)]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<AccountDeletionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Description = OpenApiConfiguration.IdentityServiceUnavailableDescription)]
    public async Task<IActionResult> RequestDeletion(CancellationToken cancellationToken = default)
    {
        var loginAt = KeycloakTokenChecks.ReadAuthenticationTime(User);
        if (loginAt == null)
        {
            return this.AnswerReauthenticationRequired();
        }

        var result = await deletionService.RequestAsync(new AccountDeletionAttempt
        {
            UserId = ProfileClaims.ReadUserId(User),
            KeycloakLoginAt = loginAt.Value,
            IpAddress = HttpContext.Connection.RemoteIpAddress
        },
        cancellationToken);

        if (result is AccountDeletionResult.ReauthenticationRequired)
        {
            return this.AnswerReauthenticationRequired();
        }

        if (result is AccountDeletionResult.Requested requested)
        {
            if (requested.AreKeycloakSessionsLeftOpen)
            {
                logger.LogWarning("Keycloak n'a pas fermé les sessions d'un compte en suppression : ses jetons d'avant la demande restent refusés.");
            }

            var erasureDay = DateOnly.FromDateTime(UsersCalendar.ConvertToUsersTime(requested.ErasesAt));
            return Ok(new AccountDeletionResponse(DeletionRequestedMessage, erasureDay));
        }

        return Problem(statusCode: StatusCodes.Status401Unauthorized, title: WalletFlowAuthentication.LoginRequiredMessage);
    }
}
