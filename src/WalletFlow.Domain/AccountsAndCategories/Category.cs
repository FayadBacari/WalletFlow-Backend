namespace WalletFlow.Domain.AccountsAndCategories;

// Catégorie de dépenses ou de revenus d'un utilisateur.
// Correspond à la table categorie du MPD (DD §6.1).
public class Category
{
    private string name = string.Empty;
    private int? monthlyBudgetInCents = null;

    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée une catégorie par le constructeur public, qui vérifie chaque règle.
    internal Category()
    {
    }

    // Crée une catégorie de ce compte, sans budget. « Autres » est la catégorie qui reçoit tout ce qu'aucune autre ne prend.
    public Category(string name, Guid userId, bool isOtherCategory = false)
    {
        UserId = EntityChecks.RequireId(userId, nameof(userId));
        IsOtherCategory = isOtherCategory;

        if (!CategoryRules.IsNameValid(name))
        {
            throw new ArgumentException("Le nom de la catégorie ne respecte pas les règles.", nameof(name));
        }

        this.name = name;
    }

    // id_categorie
    public Guid Id { get; internal init; } = Guid.NewGuid();

    // nom_categorie
    public string Name
    {
        get => name;
        internal init => name = value;
    }

    // budget_mensuel : en centimes, facultatif.
    public int? MonthlyBudgetInCents
    {
        get => monthlyBudgetInCents;
        internal init => monthlyBudgetInCents = value;
    }

    // est_categorie_autres : vrai seulement pour « Autres », qui ne se renomme ni ne se supprime.
    public bool IsOtherCategory { get; internal init; } = false;

    // id_utilisateur
    public Guid UserId { get; internal init; }

    // Donne un nouveau nom à la catégorie (GR Dépenses). « Autres » ne se renomme pas.
    // Le nom arrive déjà sous sa forme enregistrée : une autre forme est refusée (voir CategoryRules).
    public void Rename(string newName)
    {
        if (IsOtherCategory)
        {
            throw new InvalidOperationException("La catégorie « Autres » ne peut pas être renommée.");
        }

        if (newName != CategoryRules.NormalizeName(newName) || !CategoryRules.IsNameValid(newName))
        {
            throw new ArgumentException("Le nom n'a pas sa forme enregistrée, ou ne respecte pas les règles du dictionnaire de données.", nameof(newName));
        }

        name = newName;
    }

    // Fixe le budget mensuel de la catégorie, ou l'enlève avec null (GR Dépenses).
    public void ReplaceMonthlyBudget(int? newBudgetInCents)
    {
        if (!CategoryRules.IsMonthlyBudgetValid(newBudgetInCents))
        {
            throw new ArgumentOutOfRangeException(nameof(newBudgetInCents), "Un budget va de 1 à 1 000 000 000 centimes.");
        }

        monthlyBudgetInCents = newBudgetInCents;
    }
}
