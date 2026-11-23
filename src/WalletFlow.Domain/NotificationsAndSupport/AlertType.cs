namespace WalletFlow.Domain.NotificationsAndSupport;

// Type d'alerte, parmi une liste fixe de 10 types.
// Correspond à la table type_alerte du MPD (DD §9.1).
public class AlertType
{
    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Les types d'alerte sont des données de référence : seule la base les écrit.
    internal AlertType()
    {
    }

    // code_type_alerte : par exemple budget_atteint.
    public AlertKind Kind { get; internal init; }

    // libelle_type_alerte : nom affiché à l'utilisateur.
    public string Label { get; internal init; } = string.Empty;

    // est_desactivable : faux pour les alertes de sécurité.
    public bool CanBeDisabled { get; internal init; }
}
