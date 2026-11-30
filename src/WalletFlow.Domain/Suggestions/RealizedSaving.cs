namespace WalletFlow.Domain.Suggestions;

// Ce qu'une stratégie acceptée a fait économiser pendant un des 3 mois qui suivent son mois évalué (GR Stratégies).
// Correspond à la table economie_realisee du MPD (DD §7). Une seule par stratégie et par mois, mesurée une fois, au premier
// calcul mensuel qui suit la fin du mois : une opération que la banque transmet ensuite ne la change plus.
public class RealizedSaving
{
    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée une économie par le constructeur public, qui vérifie chaque règle.
    internal RealizedSaving()
    {
    }

    // Crée l'économie que cette stratégie a fait réaliser pendant ce mois mesuré, de 0 à son économie mensuelle.
    public RealizedSaving(SavingsSuggestion suggestion, DateOnly month, int amountInCents)
    {
        if (!suggestion.IsMeasurable())
        {
            throw new InvalidOperationException("Seule une stratégie acceptée, avec sa référence et sa catégorie, se mesure.");
        }

        if (!SuggestionRules.IsMeasuredMonth(suggestion.Month, month))
        {
            throw new ArgumentException("Seuls les 3 mois qui suivent le mois évalué se mesurent.", nameof(month));
        }

        if (amountInCents < 0 || amountInCents > suggestion.MonthlySavingsInCents)
        {
            throw new ArgumentException("Une économie réalisée va de 0 à l'économie de la stratégie.", nameof(amountInCents));
        }

        SuggestionId = suggestion.Id;
        Month = month;
        AmountInCents = amountInCents;
    }

    // id_suggestion
    public Guid SuggestionId { get; internal init; }

    // mois_economie : le premier jour du mois mesuré.
    public DateOnly Month { get; internal init; }

    // montant_economie : en centimes, de 0 à l'économie mensuelle de la stratégie.
    public int AmountInCents { get; internal init; }
}
