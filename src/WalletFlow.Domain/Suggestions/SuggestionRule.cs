namespace WalletFlow.Domain.Suggestions;

// Règle qui a déclenché une stratégie d'économies (regle_suggestion, DD §8).
public enum SuggestionRule
{
    CategoryOverrun,    // depassement_categorie : plus de 20 % au-dessus de la moyenne sur 3 mois
    InsufficientSavings // epargne_insuffisante : épargne du mois sous 20 % des revenus
}
