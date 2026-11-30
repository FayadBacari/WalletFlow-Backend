using WalletFlow.Domain.Suggestions;

namespace WalletFlow.Application.Suggestions;

// Une stratégie proposée, telle que l'utilisateur la voit : la règle et le mois disent pourquoi elle apparaît, le montant
// combien elle fait économiser par mois (GR Stratégies). La catégorie n'existe que pour la règle « dépassement de catégorie »,
// avec le budget que l'application propose de lui fixer, la moyenne de ses 3 mois, quand c'est un budget permis.
public record SuggestionView(
    Guid Id,
    SuggestionRule Rule,
    DateOnly Month,
    Guid? CategoryId,
    string? CategoryName,
    int MonthlySavingsInCents,
    int? ProposedBudgetInCents);

// Les stratégies proposées pour le mois évalué, et ce que l'utilisateur a déjà économisé grâce aux stratégies acceptées.
public record SuggestionList(DateOnly Month, List<SuggestionView> Suggestions, long SavedInCents);
