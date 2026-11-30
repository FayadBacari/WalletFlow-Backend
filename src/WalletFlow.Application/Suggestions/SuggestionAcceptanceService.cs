using WalletFlow.Application.Categories;
using WalletFlow.Application.Notifications;
using WalletFlow.Application.Persistence;
using WalletFlow.Domain.Suggestions;

namespace WalletFlow.Application.Suggestions;

// Cas d'utilisation : l'utilisateur connecté accepte une stratégie d'économies (GR Stratégies). Pour un dépassement, il peut
// aussi fixer le budget mensuel de la catégorie à sa moyenne des 3 mois, que l'application lui propose : la stratégie acceptée
// et le budget changent ensemble, ou rien. Les alertes de budget suivent ensuite ce nouveau budget. Une stratégie ne reçoit
// qu'une seule réponse, même après un double clic (SS §5) ; les mois qui suivent mesurent ce qu'elle fait économiser.
public class SuggestionAcceptanceService
{
    private readonly ISuggestionRepository suggestionRepository;
    private readonly ICategoryRepository categoryRepository;
    private readonly BudgetAlertService budgetAlerts;
    private readonly DatabaseChangesSavingService savingService;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux stratégies et aux catégories, la vérification des budgets, l'enregistrement avec réessai, et l'horloge
    // qui date la réponse.
    public SuggestionAcceptanceService(
        ISuggestionRepository suggestionRepository,
        ICategoryRepository categoryRepository,
        BudgetAlertService budgetAlerts,
        DatabaseChangesSavingService savingService,
        TimeProvider clock)
    {
        this.suggestionRepository = suggestionRepository;
        this.categoryRepository = categoryRepository;
        this.budgetAlerts = budgetAlerts;
        this.savingService = savingService;
        this.clock = clock;
    }

    // Accepte la stratégie, et fixe le budget proposé de sa catégorie si l'utilisateur le demande. Un nouveau budget peut déjà
    // être atteint par les dépenses du mois : ses seuils sont vérifiés juste après, comme pour tout changement de budget.
    public async Task<SuggestionAcceptanceResult> AcceptAsync(Guid userId, Guid suggestionId, bool setsBudget, CancellationToken cancellationToken = default)
    {
        var result = await savingService.SaveWithRetriesAsync(
            () => PrepareAcceptanceAsync(userId, suggestionId, setsBudget, cancellationToken),
            new SuggestionAcceptanceResult.NotSaved(),
            cancellationToken);

        if (result is SuggestionAcceptanceResult.Accepted { BudgetInCents: not null })
        {
            await budgetAlerts.CheckAsync(userId, cancellationToken);
        }

        return result;
    }

    // Un passage. Le verrou des stratégies de l'utilisateur est lu d'abord, puis écrit avec la réponse : une autre réponse, ou le
    // calcul du mois, enregistré entre-temps fait échouer cet enregistrement, et le passage suivant relit tout. Deux clics sur
    // « accepter », ou « accepter » et « ignorer » au même instant, ne donnent donc qu'une seule réponse.
    private async Task<PreparedChanges<SuggestionAcceptanceResult>> PrepareAcceptanceAsync(
        Guid userId,
        Guid suggestionId,
        bool setsBudget,
        CancellationToken cancellationToken = default)
    {
        if (!await suggestionRepository.ReadStrategiesLockAsync(userId, cancellationToken))
        {
            return PreparedChanges<SuggestionAcceptanceResult>.NothingToSave(new SuggestionAcceptanceResult.NotSaved());
        }

        var suggestion = await suggestionRepository.FindAsync(userId, suggestionId, cancellationToken);

        if (suggestion == null || suggestion.IsWithdrawn())
        {
            return PreparedChanges<SuggestionAcceptanceResult>.NothingToSave(new SuggestionAcceptanceResult.NotFound());
        }

        if (suggestion.Status != SuggestionStatus.Proposed)
        {
            return PreparedChanges<SuggestionAcceptanceResult>.NothingToSave(new SuggestionAcceptanceResult.AlreadyAnswered());
        }

        int? budgetInCents = null;

        if (setsBudget)
        {
            var proposedBudget = suggestion.FindProposedBudget();
            if (proposedBudget == null || suggestion.CategoryId is not Guid categoryId)
            {
                return PreparedChanges<SuggestionAcceptanceResult>.NothingToSave(new SuggestionAcceptanceResult.NoProposedBudget());
            }

            // La catégorie a pu être supprimée depuis la lecture de la stratégie : elle n'a alors plus rien à recevoir.
            var category = await categoryRepository.FindAsync(userId, categoryId, cancellationToken);
            if (category == null)
            {
                return PreparedChanges<SuggestionAcceptanceResult>.NothingToSave(new SuggestionAcceptanceResult.NotFound());
            }

            category.ReplaceMonthlyBudget(proposedBudget);
            budgetInCents = proposedBudget;
        }

        suggestion.Accept(clock.GetUtcNow().UtcDateTime);
        suggestionRepository.PrepareStrategiesLockCheck(userId);

        return PreparedChanges<SuggestionAcceptanceResult>.SaveThenReturn(new SuggestionAcceptanceResult.Accepted { BudgetInCents = budgetInCents });
    }
}
