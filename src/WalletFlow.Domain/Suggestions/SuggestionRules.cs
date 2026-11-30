using WalletFlow.Domain.AccountsAndCategories;

namespace WalletFlow.Domain.Suggestions;

// Règles fixes des stratégies d'économies (GR Stratégies, DD §7, §8 et §12) : le mois évalué, ce que chaque règle fait
// économiser par mois et sa référence, le budget proposé quand l'utilisateur accepte un dépassement, la mesure des économies
// réalisées, et la pause de 30 jours après une stratégie ignorée. Chaque calcul se fait en centimes entiers, sans arrondi
// caché : un seuil de 20 % se compare en multipliant, jamais en divisant.
public static class SuggestionRules
{
    public const int OverrunPercent = 20;
    public const int SavingsRatePercent = 20;
    public const int MaximumSavingsInCents = 1_000_000_000;

    // Les mois mesurés après le mois évalué d'une stratégie acceptée (GR Stratégies).
    public const int MeasuredMonthCount = 3;

    // Le jour du mois à partir duquel le mois d'avant est calculé : la banque a eu le temps de transmettre ses dernières
    // opérations, même après un week-end et un jour férié comme le 1er novembre (GR Stratégies, DD §12).
    public const int CalculationDay = 5;

    // La pause après une suggestion ignorée : 30 jours, comptés à partir de la réponse.
    public static readonly TimeSpan IgnoredPause = TimeSpan.FromDays(30);

    // Le mois évalué, à Paris : le mois d'avant à partir du 5, celui d'encore avant du 1er au 4 (DD §8).
    public static DateOnly FindEvaluatedMonth(DateOnly today)
    {
        var monthsBack = today.Day < CalculationDay ? 2 : 1;

        return new DateOnly(today.Year, today.Month, 1).AddMonths(-monthsBack);
    }

    // Règle 1 : la catégorie a dépensé ce mois-ci plus de 20 % au-dessus de sa moyenne des 3 mois d'avant.
    // Les totaux sont nets, comme dans les graphiques (GR Dépenses) : négatifs pour une dépense.
    // Seule une catégorie dont la moyenne est une dépense compte. L'économie est ce qui dépasse la moyenne.
    // Renvoie null quand la règle ne se déclenche pas.
    public static int? FindCategoryOverrunSavings(long monthNetInCents, long previousMonthsNetInCents)
    {
        var monthExpenseInCents = ChartRules.ExpenseOf(monthNetInCents);
        var previousExpenseInCents = ChartRules.ExpenseOf(previousMonthsNetInCents);

        if (previousExpenseInCents == 0)
        {
            return null;
        }

        // dépense > moyenne × 1,2, avec moyenne = total ÷ 3 : dépense × 3 × 100 > total × 120, sans division.
        var monthCount = ChartRules.AverageMonthCount;
        if (monthExpenseInCents * monthCount * 100 <= previousExpenseInCents * (100 + OverrunPercent))
        {
            return null;
        }

        var savingsInCents = monthExpenseInCents - ChartRules.AverageOf(previousExpenseInCents, monthCount);

        return Limit(savingsInCents);
    }

    // La référence d'un dépassement : la dépense de la catégorie pendant le mois évalué, figée au calcul (DD §8). Sa moyenne
    // des 3 mois vaut cette référence moins l'économie.
    public static long FindOverrunReference(long monthNetInCents)
    {
        return ChartRules.ExpenseOf(monthNetInCents);
    }

    // Règle 2 : l'épargne du mois (revenus moins dépenses) est sous 20 % des revenus, pour un mois qui a des revenus.
    // L'économie est ce qui manque pour atteindre 20 %, arrondi au centime du dessus : la placer suffit à les atteindre.
    // Renvoie null quand la règle ne se déclenche pas.
    public static int? FindMissingSavings(long incomeInCents, long expenseInCents)
    {
        if (incomeInCents <= 0)
        {
            return null;
        }

        var savingsInCents = incomeInCents - expenseInCents;
        var missingTimesHundred = incomeInCents * SavingsRatePercent - savingsInCents * 100;

        if (missingTimesHundred <= 0)
        {
            return null;
        }

        return Limit((missingTimesHundred + 99) / 100);
    }

    // La référence de l'épargne du mois : les revenus moins les dépenses du mois évalué, négative quand l'utilisateur a dépensé
    // plus qu'il n'a gagné. Figée au calcul (DD §8).
    public static long FindSavingsReference(long incomeInCents, long expenseInCents)
    {
        return incomeInCents - expenseInCents;
    }

    // Le budget que l'application propose quand l'utilisateur accepte un dépassement : la moyenne des 3 mois de la catégorie,
    // qui vaut la référence moins l'économie (GR Stratégies). Renvoie null si ce n'est pas un budget permis, ou si l'économie
    // a été plafonnée : la moyenne ne se retrouve plus alors.
    public static int? FindProposedBudget(long referenceInCents, int monthlySavingsInCents)
    {
        if (monthlySavingsInCents >= MaximumSavingsInCents)
        {
            return null;
        }

        var averageInCents = referenceInCents - monthlySavingsInCents;
        if (averageInCents < 1 || averageInCents > CategoryRules.MaximumMonthlyBudgetInCents)
        {
            return null;
        }

        return (int)averageInCents;
    }

    // Renvoie vrai si ce mois, noté par son premier jour, est un des 3 mois mesurés d'une stratégie de ce mois évalué.
    public static bool IsMeasuredMonth(DateOnly suggestionMonth, DateOnly month)
    {
        return month.Day == 1 && month > suggestionMonth && month <= suggestionMonth.AddMonths(MeasuredMonthCount);
    }

    // L'économie réalisée d'un dépassement pendant un mois mesuré : ce que la catégorie a dépensé en moins que pendant le mois
    // évalué, entre zéro et l'économie de la stratégie (GR Stratégies). Le total est net : un remboursement réduit la dépense.
    public static int FindOverrunRealizedSavings(long referenceInCents, long monthNetInCents, int monthlySavingsInCents)
    {
        return Bound(referenceInCents - ChartRules.ExpenseOf(monthNetInCents), monthlySavingsInCents);
    }

    // L'économie réalisée de l'épargne du mois pendant un mois mesuré : ce que l'utilisateur a épargné en plus que pendant le
    // mois évalué, entre zéro et l'économie de la stratégie (GR Stratégies).
    public static int FindSavingsRealizedSavings(long referenceInCents, long incomeInCents, long expenseInCents, int monthlySavingsInCents)
    {
        return Bound(incomeInCents - expenseInCents - referenceInCents, monthlySavingsInCents);
    }

    // Renvoie vrai si une stratégie ignorée à cette date met encore sa règle en pause : pendant 30 jours exactement.
    public static bool IsPaused(DateTime ignoredAt, DateTime now)
    {
        return now < ignoredAt + IgnoredPause;
    }

    // Une économie va de 1 centime à 1 000 000 000 centimes (DD §8) : moins d'un centime ne se propose pas,
    // et une somme plus grande s'arrête au maximum.
    private static int? Limit(long savingsInCents)
    {
        if (savingsInCents < 1)
        {
            return null;
        }

        if (savingsInCents > MaximumSavingsInCents)
        {
            return MaximumSavingsInCents;
        }

        return (int)savingsInCents;
    }

    // Garde une économie réalisée entre zéro et l'économie de la stratégie : un mois où l'utilisateur a dépensé plus ne lui
    // retire rien, et un mois où il a dépensé beaucoup moins ne compte pas plus que ce que la stratégie promettait.
    private static int Bound(long savedInCents, int monthlySavingsInCents)
    {
        if (savedInCents < 0)
        {
            return 0;
        }

        if (savedInCents > monthlySavingsInCents)
        {
            return monthlySavingsInCents;
        }

        return (int)savedInCents;
    }
}
