using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Application.AccountSettings;

namespace WalletFlow.Api.Controllers;

// Profil de l'utilisateur connecté : sa lecture, et le changement du nom et du prénom (GR Compte).
// Ces routes demandent un jeton de Keycloak, que [Authorize] redit, comme toute route (voir Program.cs).
[ApiController]
[Route("api/account")]
[Authorize]
public class AccountProfileController : ControllerBase
{
    public const string NameSavedMessage = "Ton nom et ton prénom sont enregistrés.";

    private readonly ProfileService profileService;
    private readonly PersonalNameChangeService nameChangeService;

    // Reçoit les cas d'utilisation du profil.
    public AccountProfileController(ProfileService profileService, PersonalNameChangeService nameChangeService)
    {
        this.profileService = profileService;
        this.nameChangeService = nameChangeService;
    }

    // GET api/account/profile : l'adresse, le nom, le prénom et l'état de la double authentification.
    // Ce sont des données personnelles : aucun navigateur ni intermédiaire ne doit les garder.
    [HttpGet("profile")]
    [ProducesResponseType<AccountProfileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProfile(CancellationToken cancellationToken = default)
    {
        var profile = await profileService.FindAsync(ProfileClaims.ReadUserId(User), cancellationToken);

        // Un jeton dont le profil n'existe pas est refusé avant l'action (voir ProfileRequiredFilter) : ce cas ne vient que d'un
        // effacement pendant la requête.
        if (profile == null)
        {
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: WalletFlowAuthentication.LoginRequiredMessage);
        }

        return Ok(new AccountProfileResponse(profile.Email, profile.LastName, profile.FirstName, profile.IsTwoFactorEnabled));
    }

    // POST api/account/name : enregistre le nom et le prénom. Un champ vide efface ce qu'il y avait.
    [HttpPost("name")]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeName(ChangePersonalNameRequest request, CancellationToken cancellationToken = default)
    {
        var result = await nameChangeService.ChangeAsync(
            ProfileClaims.ReadUserId(User),
            request.LastName,
            request.FirstName,
            cancellationToken);

        if (result is PersonalNameChangeResult.Changed)
        {
            return Ok(new MessageResponse(NameSavedMessage));
        }

        if (result is PersonalNameChangeResult.RefusedByRules refusal)
        {
            return AnswerRefusedByRules(refusal);
        }

        return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.AccountChangedMeanwhile);
    }

    // Donne le message de chaque champ refusé.
    private ActionResult AnswerRefusedByRules(PersonalNameChangeResult.RefusedByRules refusal)
    {
        if (refusal.IsLastNameInvalid)
        {
            ModelState.AddModelError(nameof(ChangePersonalNameRequest.LastName), ErrorMessages.PersonalNameBreaksRules);
        }

        if (refusal.IsFirstNameInvalid)
        {
            ModelState.AddModelError(nameof(ChangePersonalNameRequest.FirstName), ErrorMessages.PersonalNameBreaksRules);
        }

        return ValidationProblem();
    }
}
