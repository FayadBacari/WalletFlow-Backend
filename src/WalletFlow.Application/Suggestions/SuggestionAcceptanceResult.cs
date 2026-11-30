namespace WalletFlow.Application.Suggestions;

// Résultat de l'acceptation d'une stratégie : toujours une seule des formes écrites dans ce fichier.
public abstract class SuggestionAcceptanceResult
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private SuggestionAcceptanceResult()
    {
    }

    // La stratégie est acceptée. Si l'utilisateur l'a demandé, le budget de sa catégorie vaut maintenant BudgetInCents.
    public sealed class Accepted : SuggestionAcceptanceResult
    {
        public required int? BudgetInCents { get; init; }
    }

    // La stratégie n'existe pas, elle est à un autre utilisateur, ou sa catégorie a été supprimée.
    public sealed class NotFound : SuggestionAcceptanceResult
    {
    }

    // La stratégie a déjà été acceptée ou ignorée : elle ne change plus.
    public sealed class AlreadyAnswered : SuggestionAcceptanceResult
    {
    }

    // L'utilisateur demande le budget proposé, mais la stratégie n'en propose aucun : ce n'est pas un dépassement, ou sa
    // moyenne n'est pas un budget permis. Rien n'est changé.
    public sealed class NoProposedBudget : SuggestionAcceptanceResult
    {
    }

    // D'autres requêtes ont écrit au même instant à chaque essai, ou le compte n'existe plus : rien n'est enregistré.
    public sealed class NotSaved : SuggestionAcceptanceResult
    {
    }
}
