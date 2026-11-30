using WalletFlow.Application.Persistence;
using WalletFlow.Domain.Suggestions;

namespace WalletFlow.Application.Suggestions;

// Cas d'utilisation : l'utilisateur connecté ignore une stratégie d'économies (GR Stratégies). Elle ne réapparaît pas, et sa
// règle, avec sa catégorie pour un dépassement, ne propose plus rien pendant 30 jours. Une stratégie ignorée ne change plus.
public class SuggestionDismissalService
{
    private readonly ISuggestionRepository suggestionRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux stratégies, l'enregistrement avec réessai, et l'horloge qui date la réponse.
    public SuggestionDismissalService(
        ISuggestionRepository suggestionRepository,
        DatabaseChangesSavingService savingService,
        TimeProvider clock)
    {
        this.suggestionRepository = suggestionRepository;
        this.savingService = savingService;
        this.clock = clock;
    }

    // Ignore la stratégie.
    public async Task<SuggestionDismissalResult> DismissAsync(Guid userId, Guid suggestionId, CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(
            () => PrepareDismissalAsync(userId, suggestionId, cancellationToken),
            new SuggestionDismissalResult.NotSaved(),
            cancellationToken);
    }

    // Un passage. Comme pour l'acceptation, le verrou des stratégies est lu d'abord puis écrit : « ignorer » et « accepter »
    // au même instant ne donnent qu'une seule réponse, et le second trouve la stratégie déjà répondue.
    private async Task<PreparedChanges<SuggestionDismissalResult>> PrepareDismissalAsync(Guid userId, Guid suggestionId, CancellationToken cancellationToken = default)
    {
        if (!await suggestionRepository.ReadStrategiesLockAsync(userId, cancellationToken))
        {
            return PreparedChanges<SuggestionDismissalResult>.NothingToSave(new SuggestionDismissalResult.NotSaved());
        }

        var suggestion = await suggestionRepository.FindAsync(userId, suggestionId, cancellationToken);

        if (suggestion == null || suggestion.IsWithdrawn())
        {
            return PreparedChanges<SuggestionDismissalResult>.NothingToSave(new SuggestionDismissalResult.NotFound());
        }

        if (suggestion.Status != SuggestionStatus.Proposed)
        {
            return PreparedChanges<SuggestionDismissalResult>.NothingToSave(new SuggestionDismissalResult.AlreadyAnswered());
        }

        suggestion.Ignore(clock.GetUtcNow().UtcDateTime);
        suggestionRepository.PrepareStrategiesLockCheck(userId);

        return PreparedChanges<SuggestionDismissalResult>.SaveThenReturn(new SuggestionDismissalResult.Dismissed());
    }
}
