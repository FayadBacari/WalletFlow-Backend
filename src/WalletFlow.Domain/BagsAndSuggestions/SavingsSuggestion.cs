namespace WalletFlow.Domain.BagsAndSuggestions;

// Suggestion d'épargne proposée par l'application.
// Correspond à la table suggestion du MPD (DD §8). Les dates sont en UTC.
// Une suggestion naît proposée. Elle peut ensuite être acceptée ou ignorée, une seule fois : ces deux états ne changent plus (GR Sacs).
public class SavingsSuggestion
{
    private SuggestionStatus status = SuggestionStatus.Proposed;
    private DateTime? statusChangedAt = null;

    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée une suggestion par le constructeur public, qui vérifie chaque règle.
    internal SavingsSuggestion()
    {
    }

    // Crée une suggestion proposée à ce compte pour ce mois (GR Sacs). Seul un dépassement vise une catégorie, et il en vise
    // toujours une.
    public SavingsSuggestion(SuggestionRule rule, DateOnly month, int monthlySavingsInCents, Guid userId, Guid? categoryId)
    {
        Rule = EntityChecks.RequireDefined(rule, nameof(rule));

        if (month.Day != 1)
        {
            throw new ArgumentException("Une suggestion porte sur le premier jour d'un mois.", nameof(month));
        }

        if (monthlySavingsInCents < 1 || monthlySavingsInCents > SuggestionRules.MaximumSavingsInCents)
        {
            throw new ArgumentException("L'économie proposée est hors des limites.", nameof(monthlySavingsInCents));
        }

        if ((rule == SuggestionRule.CategoryOverrun) != (categoryId != null))
        {
            throw new ArgumentException("Seul un dépassement de catégorie vise une catégorie.", nameof(categoryId));
        }

        Month = month;
        MonthlySavingsInCents = monthlySavingsInCents;
        UserId = EntityChecks.RequireId(userId, nameof(userId));
        CategoryId = EntityChecks.RequireOptionalId(categoryId, nameof(categoryId));
    }

    // id_suggestion
    public Guid Id { get; internal init; } = Guid.NewGuid();

    // regle_suggestion
    public SuggestionRule Rule { get; internal init; }

    // mois_suggestion : premier jour du mois évalué, le dernier mois complet à Paris.
    public DateOnly Month { get; internal init; }

    // economie_mensuelle : économie estimée par mois, en centimes, de 1 à 1 000 000 000.
    public int MonthlySavingsInCents { get; internal init; }

    // statut_suggestion : proposée par défaut.
    public SuggestionStatus Status
    {
        get => status;
        internal init => status = value;
    }

    // date_statut_suggestion : la date de la réponse. Une suggestion ignorée met sa règle en pause pendant 30 jours.
    public DateTime? StatusChangedAt
    {
        get => statusChangedAt;
        internal init => statusChangedAt = value;
    }

    // id_utilisateur
    public Guid UserId { get; internal init; }

    // id_categorie : seulement pour la règle « dépassement de catégorie ». Vide quand la catégorie a été supprimée.
    public Guid? CategoryId { get; internal init; }

    // Renvoie vrai si la suggestion est retirée : encore proposée, mais sa catégorie a été supprimée (GR Sacs).
    // L'effacement de la catégorie l'efface aussi ; ce test couvre une suggestion enregistrée au même instant.
    public bool IsWithdrawn()
    {
        return status == SuggestionStatus.Proposed && Rule == SuggestionRule.CategoryOverrun && CategoryId == null;
    }

    // Note que l'utilisateur a accepté la suggestion : son montant, ou un montant plus petit, va dans un sac (GR Sacs).
    public void Accept(DateTime now)
    {
        Answer(SuggestionStatus.Accepted, now);
    }

    // Note que l'utilisateur a ignoré la suggestion (GR Sacs).
    public void Ignore(DateTime now)
    {
        Answer(SuggestionStatus.Ignored, now);
    }

    // Donne la réponse de l'utilisateur. Une suggestion déjà acceptée ou ignorée ne change plus : une seconde réponse est refusée.
    private void Answer(SuggestionStatus answer, DateTime now)
    {
        if (status != SuggestionStatus.Proposed)
        {
            throw new InvalidOperationException("La suggestion a déjà reçu une réponse : elle ne change plus.");
        }

        status = answer;
        statusChangedAt = now;
    }
}
