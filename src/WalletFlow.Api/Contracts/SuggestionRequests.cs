using System.Text.Json.Serialization;

namespace WalletFlow.Api.Contracts;

// Données envoyées pour accepter une stratégie d'économies (GR Stratégies) : vrai pour fixer aussi le budget mensuel de sa
// catégorie au budget proposé, faux pour accepter seulement. Le champ doit être écrit : une requête incomplète ne change
// jamais un budget par erreur. Seul ce champ est lu (SS §4).
public class SuggestionAcceptanceRequest
{
    [JsonRequired]
    public bool SetBudget { get; set; }
}
