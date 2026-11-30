using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;

namespace WalletFlow.Api.Controllers;

// Inscription d'un visiteur (GR Auth). Cette route est appelée sans session : elle n'a donc
// ni besoin d'être connecté, ni besoin du jeton anti-CSRF (SS §6).
[ApiController]
[Route("api/account")]
[AllowAnonymous]
[IgnoreAntiforgeryToken]
public class AccountRegistrationController : ControllerBase
{
    // Le même message pour toute inscription acceptée, que l'adresse soit libre ou déjà utilisée (SS §2).
    public const string AcceptedMessage =
        "Un e-mail va être envoyé à cette adresse pour finaliser l'inscription.";

    public const string NotSavedMessage = "L'inscription n'a pas pu être enregistrée. Réessaie dans quelques minutes.";

    private readonly AccountRegistrationService registrationService;
    private readonly ILogger<AccountRegistrationController> logger;

    // Reçoit le cas d'utilisation de l'inscription et le journal technique.
    public AccountRegistrationController(
        AccountRegistrationService registrationService,
        ILogger<AccountRegistrationController> logger)
    {
        this.registrationService = registrationService;
        this.logger = logger;
    }

    // POST api/account/register : crée un compte, et met dans la file l'e-mail qui confirme son adresse.
    // Une adresse libre écrit un compte et ses catégories, une adresse non confirmée change son compte, une adresse confirmée
    // n'écrit que l'avis à son propriétaire : la durée minimale cache ces écarts. L'e-mail part ensuite, par la file : la durée
    // de la réponse ne dépend pas du serveur d'e-mails (SS §2).
    [HttpPost("register")]
    [ServiceFilter(typeof(MinimumAnswerDurationFilter))]
    [RouteLimit(RateLimitingConfiguration.SignupPolicy)]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumAccountRequestBytes)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Description = OpenApiConfiguration.RegistrationUnavailableDescription)]
    public async Task<IActionResult> Register(RegisterAccountRequest request, CancellationToken cancellationToken = default)
    {
        var result = await registrationService.RegisterAsync(
            new RegistrationAttempt
            {
                EmailAddress = request.Email,
                Password = request.Password,
                AcceptsTerms = request.AcceptsTerms,
                ConfirmsAdult = request.ConfirmsAdult
            },
            cancellationToken);

        if (result is AccountRegistrationResult.RefusedByRules refusal)
        {
            return AnswerRefusedByRules(refusal, request);
        }

        if (result is AccountRegistrationResult.PasswordBreached)
        {
            ModelState.AddModelError(nameof(RegisterAccountRequest.Password), ErrorMessages.BreachedPassword);
            return ValidationProblem();
        }

        if (result is AccountRegistrationResult.TooManyRequests)
        {
            return this.AnswerTooManyRequests(RetryDelays.PerEmailAddress);
        }

        if (result is AccountRegistrationResult.NotSaved)
        {
            return AnswerNotSaved();
        }

        return Ok(new MessageResponse(AcceptedMessage));
    }

    // Note l'échec dans le journal, sans l'adresse (SS §7), et invite le visiteur à réessayer.
    private ObjectResult AnswerNotSaved()
    {
        logger.LogWarning(
            "L'inscription n'a pas pu être enregistrée : {NombreDePassages} passages ont tous buté sur une autre requête.",
            DatabaseChangesSavingService.MaximumTries);

        return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: NotSavedMessage);
    }

    // Donne le message de chaque champ refusé.
    private ActionResult AnswerRefusedByRules(AccountRegistrationResult.RefusedByRules refusal, RegisterAccountRequest request)
    {
        if (refusal.AreTermsRefused && !request.AcceptsTerms)
        {
            ModelState.AddModelError(nameof(RegisterAccountRequest.AcceptsTerms), ErrorMessages.TermsNotAccepted);
        }

        if (refusal.AreTermsRefused && !request.ConfirmsAdult)
        {
            ModelState.AddModelError(nameof(RegisterAccountRequest.ConfirmsAdult), ErrorMessages.AdultNotConfirmed);
        }

        if (refusal.IsEmailInvalid)
        {
            ModelState.AddModelError(nameof(RegisterAccountRequest.Email), ErrorMessages.InvalidEmailAddress);
        }

        if (refusal.IsPasswordInvalid)
        {
            ModelState.AddModelError(nameof(RegisterAccountRequest.Password), ErrorMessages.PasswordBreaksRules);
        }

        return ValidationProblem();
    }
}
