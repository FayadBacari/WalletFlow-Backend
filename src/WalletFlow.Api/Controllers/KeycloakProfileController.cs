using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.AccountSettings;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.Controllers;

// Création de l'espace WalletFlow d'un compte Keycloak, à sa première connexion (GR Auth) : la personne accepte les CGU et
// déclare être majeure, puis son profil naît avec ses catégories par défaut. La route demande un jeton de Keycloak, que
// [Authorize] redit, comme toute route (voir Program.cs).
[ApiController]
[Route("api/account")]
[Authorize]
public class KeycloakProfileController : ControllerBase
{
    private readonly KeycloakProfileCreationService creationService;
    private readonly ProfileService profileService;

    // Reçoit les cas d'utilisation du profil.
    public KeycloakProfileController(KeycloakProfileCreationService creationService, ProfileService profileService)
    {
        this.creationService = creationService;
        this.profileService = profileService;
    }

    // POST api/account/profile : crée le profil, ou rend celui qui existe déjà. La réponse est celle de GET api/account/profile.
    // Répond 401 si le compte n'existe plus chez Keycloak, et 503 si Keycloak ne répond pas.
    [HttpPost("profile")]
    [AllowWithoutProfile]
    [RouteLimit(RateLimitingConfiguration.ProfileCreationPolicy)]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<AccountProfileResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateProfile(CreateProfileRequest request, CancellationToken cancellationToken = default)
    {
        // Le jeton est déjà vérifié : son identifiant de compte est un UUID (voir KeycloakTokenChecks).
        var keycloakSubject = Guid.Parse(User.FindFirstValue(WalletFlowAuthentication.SubjectClaim)!);

        var result = await creationService.CreateAsync(
            keycloakSubject,
            User.FindFirstValue(WalletFlowAuthentication.EmailClaim),
            User.FindFirstValue(WalletFlowAuthentication.EmailVerifiedClaim) == "true",
            request.AcceptsTerms && request.ConfirmsAdult,
            cancellationToken);

        switch (result)
        {
            case KeycloakProfileCreationResult.Ready ready:
                return await AnswerProfileAsync(ready.UserId, cancellationToken);
            case KeycloakProfileCreationResult.TermsRefused:
                return AnswerTermsRefused(request);
            case KeycloakProfileCreationResult.EmailNotConfirmed:
                return Problem(statusCode: StatusCodes.Status403Forbidden, title: ErrorMessages.KeycloakEmailNotConfirmed);
            case KeycloakProfileCreationResult.EmailInvalid:
                return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.KeycloakEmailInvalid);
            case KeycloakProfileCreationResult.KeycloakAccountMissing:
                return Problem(statusCode: StatusCodes.Status401Unauthorized, title: WalletFlowAuthentication.LoginRequiredMessage);
            default:
                return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.AccountChangedMeanwhile);
        }
    }

    // Rend le profil créé ou retrouvé, comme GET api/account/profile.
    private async Task<IActionResult> AnswerProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var profile = await profileService.FindAsync(userId, cancellationToken);

        // Le profil vient d'être créé ou lu : ce cas ne vient que d'un effacement pendant la requête.
        if (profile == null)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.AccountChangedMeanwhile);
        }

        return Ok(new AccountProfileResponse(profile.Email, profile.LastName, profile.FirstName, profile.IsTwoFactorEnabled));
    }

    // Donne le message de chaque case des CGU restée vide, sous son nom JSON, comme l'inscription.
    private ActionResult AnswerTermsRefused(CreateProfileRequest request)
    {
        if (!request.AcceptsTerms)
        {
            ModelState.AddModelError(nameof(CreateProfileRequest.AcceptsTerms), ErrorMessages.TermsNotAccepted);
        }

        if (!request.ConfirmsAdult)
        {
            ModelState.AddModelError(nameof(CreateProfileRequest.ConfirmsAdult), ErrorMessages.AdultNotConfirmed);
        }

        return ValidationProblem(ModelState);
    }
}
