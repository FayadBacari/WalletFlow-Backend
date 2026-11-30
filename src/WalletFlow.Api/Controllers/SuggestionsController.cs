using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Filters;
using WalletFlow.Application.Security;
using WalletFlow.Application.Suggestions;

namespace WalletFlow.Api.Controllers;

// Stratégies d'économies de l'utilisateur connecté (nom technique : suggestions) : la liste avec les économies réalisées,
// l'acceptation et l'ignorance (GR Stratégies).
// Ces routes demandent une session, que [Authorize] redit, et le jeton anti-CSRF, comme toute route
// (voir Program.cs). La stratégie d'un autre utilisateur répond 404, comme une adresse qui n'existe pas (SS §4).
[ApiController]
[Route("api/suggestions")]
[Authorize]
public class SuggestionsController : ControllerBase
{
    private readonly SuggestionListService listService;
    private readonly SuggestionAcceptanceService acceptanceService;
    private readonly SuggestionDismissalService dismissalService;
    private readonly ForeignAccessJournalService foreignAccessJournal;

    // Reçoit les cas d'utilisation des stratégies.
    public SuggestionsController(
        SuggestionListService listService,
        SuggestionAcceptanceService acceptanceService,
        SuggestionDismissalService dismissalService,
        ForeignAccessJournalService foreignAccessJournal)
    {
        this.listService = listService;
        this.acceptanceService = acceptanceService;
        this.dismissalService = dismissalService;
        this.foreignAccessJournal = foreignAccessJournal;
    }

    // GET api/suggestions : les stratégies du dernier mois complet et ce que l'utilisateur a économisé. La tâche horaire les
    // calcule à partir du 5 : la lecture ne change rien (SS §6). Ce sont des données financières : aucun navigateur ni
    // intermédiaire ne doit les garder.
    [HttpGet]
    [RouteLimit(RateLimitingConfiguration.CostlyReadPolicy)]
    [ProducesResponseType<SuggestionListResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken = default)
    {
        var list = await listService.ListAsync(SessionClaims.ReadUserId(User), cancellationToken);
        var suggestions = list.Suggestions
            .Select(view => new SuggestionResponse(
                view.Id,
                WebsiteNames.Of(view.Rule),
                view.Month,
                view.CategoryId,
                view.CategoryName,
                view.MonthlySavingsInCents,
                view.ProposedBudgetInCents))
            .ToList();

        return Ok(new SuggestionListResponse(list.Month, suggestions, list.SavedInCents));
    }

    // POST api/suggestions/{id}/accept : accepte la stratégie et, si l'utilisateur le demande, fixe le budget mensuel de sa
    // catégorie au budget proposé. Les deux changent ensemble, ou rien.
    [HttpPost("{suggestionId:guid}/accept")]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumSuggestionRequestBytes)]
    [ProducesResponseType<SuggestionAcceptanceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Accept(Guid suggestionId, SuggestionAcceptanceRequest request, CancellationToken cancellationToken = default)
    {
        var result = await acceptanceService.AcceptAsync(
            SessionClaims.ReadUserId(User),
            suggestionId,
            request.SetBudget,
            cancellationToken);

        if (result is SuggestionAcceptanceResult.Accepted accepted)
        {
            return Ok(new SuggestionAcceptanceResponse(accepted.BudgetInCents));
        }

        if (result is SuggestionAcceptanceResult.NotFound)
        {
            await RecordForeignAccessAsync(OwnedResource.Suggestion, suggestionId);

            return Problem(statusCode: StatusCodes.Status404NotFound);
        }

        if (result is SuggestionAcceptanceResult.AlreadyAnswered)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.SuggestionAlreadyAnswered);
        }

        if (result is SuggestionAcceptanceResult.NoProposedBudget)
        {
            return AnswerFieldRefused(nameof(SuggestionAcceptanceRequest.SetBudget), ErrorMessages.StrategyWithoutBudget);
        }

        return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.StrategiesChangedMeanwhile);
    }

    // POST api/suggestions/{id}/ignore : ignore la stratégie. Sa règle ne propose plus rien pendant 30 jours.
    [HttpPost("{suggestionId:guid}/ignore")]
    [RequestSizeLimit(RequestSizeConfiguration.MaximumSuggestionRequestBytes)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Ignore(Guid suggestionId, CancellationToken cancellationToken = default)
    {
        var result = await dismissalService.DismissAsync(SessionClaims.ReadUserId(User), suggestionId, cancellationToken);

        if (result is SuggestionDismissalResult.Dismissed)
        {
            return NoContent();
        }

        if (result is SuggestionDismissalResult.NotFound)
        {
            await RecordForeignAccessAsync(OwnedResource.Suggestion, suggestionId);

            return Problem(statusCode: StatusCodes.Status404NotFound);
        }

        if (result is SuggestionDismissalResult.AlreadyAnswered)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.SuggestionAlreadyAnswered);
        }

        return Problem(statusCode: StatusCodes.Status409Conflict, title: ErrorMessages.StrategiesChangedMeanwhile);
    }

    // Note au journal si la ressource visée est à un autre utilisateur (SS §11). La réponse reste la même dans tous les cas.
    private async Task RecordForeignAccessAsync(OwnedResource resource, Guid resourceId)
    {
        await foreignAccessJournal.RecordIfForeignAsync(
            SessionClaims.ReadUserId(User),
            HttpContext.Connection.RemoteIpAddress,
            resource,
            resourceId);
    }

    // Donne le message d'un champ refusé.
    private ActionResult AnswerFieldRefused(string field, string message)
    {
        ModelState.AddModelError(field, message);

        return ValidationProblem();
    }
}
