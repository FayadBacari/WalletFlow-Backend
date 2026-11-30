namespace WalletFlow.Api.Contracts;

// Une stratégie d'économies proposée (GR Stratégies). Rule vaut « categoryOverrun » ou « insufficientSavings » : avec le mois
// et la catégorie, elle dit pourquoi la stratégie apparaît. Le montant est ce qu'elle fait économiser par mois, en centimes.
// ProposedBudgetInCents est le budget mensuel que l'application propose pour la catégorie d'un dépassement, sa moyenne des
// 3 mois d'avant, ou null s'il n'y en a aucun. Le nom de la catégorie est du contenu non fiable : le site l'affiche toujours
// comme du texte, jamais comme du HTML (SS §5).
public record SuggestionResponse(
    Guid Id,
    string Rule,
    DateOnly Month,
    Guid? CategoryId,
    string? CategoryName,
    int MonthlySavingsInCents,
    int? ProposedBudgetInCents);

// Les stratégies du dernier mois complet, les plus grosses économies d'abord, et ce que l'utilisateur a déjà économisé
// grâce aux stratégies acceptées, en centimes (DD §11).
public record SuggestionListResponse(DateOnly Month, List<SuggestionResponse> Suggestions, long SavedInCents);

// La stratégie est acceptée. NewBudgetInCents est le budget mensuel que sa catégorie vient de recevoir, ou null si
// l'utilisateur n'a pas demandé le budget proposé : rien d'autre n'a changé.
public record SuggestionAcceptanceResponse(int? NewBudgetInCents);
