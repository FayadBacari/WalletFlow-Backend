namespace WalletFlow.Domain.Suggestions;

// État d'une stratégie d'économies (statut_suggestion, DD §8).
public enum SuggestionStatus
{
    Proposed, // proposee
    Accepted, // acceptee
    Ignored   // ignoree
}
