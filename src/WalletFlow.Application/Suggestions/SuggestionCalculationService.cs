using WalletFlow.Application.Notifications;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Transactions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.NotificationsAndSupport;

namespace WalletFlow.Application.Suggestions;

// Cas d'utilisation : calcule les stratégies d'économies du mois évalué d'un utilisateur (GR Stratégies). Elles portent sur le
// dernier mois complet, à Paris, et sont calculées une seule fois, à partir du 5 du mois suivant, par la tâche de fond
// seulement : lire la liste ne calcule rien (SS §6). Une opération que la banque transmet après le calcul ne les change plus.
// Au même calcul, ce mois est mesuré pour chaque stratégie acceptée dont il est un des 3 mois qui suivent le mois évalué : ce
// qu'elle a fait économiser est gardé (DD §7). Les stratégies restées sans réponse des mois d'avant sont effacées, comme les
// stratégies ignorées dont la pause de 30 jours est finie (DD §8). Ces dernières sont aussi effacées à chaque passage de la
// tâche, même sans calcul : un utilisateur sans opération nouvelle n'a plus de calcul. Si le calcul propose au moins une
// stratégie, l'alerte du mois part avec lui.
public class SuggestionCalculationService
{
    // Le nombre d'utilisateurs que la tâche de fond lit à la fois.
    public const int UserBatchSize = 100;

    private readonly ISuggestionRepository suggestionRepository;
    private readonly ITransactionRepository transactionRepository;
    private readonly AlertPreparation alertPreparation;
    private readonly DatabaseChangesSavingService savingService;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux stratégies et aux opérations, la préparation des alertes, l'enregistrement avec réessai, et l'horloge
    // qui donne le mois évalué.
    public SuggestionCalculationService(
        ISuggestionRepository suggestionRepository,
        ITransactionRepository transactionRepository,
        AlertPreparation alertPreparation,
        DatabaseChangesSavingService savingService,
        TimeProvider clock)
    {
        this.suggestionRepository = suggestionRepository;
        this.transactionRepository = transactionRepository;
        this.alertPreparation = alertPreparation;
        this.savingService = savingService;
        this.clock = clock;
    }

    // Le mois évalué aujourd'hui, à Paris.
    public DateOnly FindEvaluatedMonth()
    {
        return SuggestionRules.FindEvaluatedMonth(UsersCalendar.FindToday(clock.GetUtcNow()));
    }

    // Donne, dans l'ordre de leur identifiant, au plus ce nombre d'utilisateurs après celui-ci dont ce mois attend
    // son calcul : la tâche de fond les parcourt ainsi tous, même si le calcul de l'un d'eux échoue.
    public async Task<List<Guid>> FindUsersToCalculateAsync(DateOnly month, Guid? afterUserId, int count, CancellationToken cancellationToken = default)
    {
        return await suggestionRepository.FindUsersToCalculateAsync(month, afterUserId, count, cancellationToken);
    }

    // Efface, chez tous les utilisateurs, les stratégies ignorées dont la pause de 30 jours est finie (DD §8), et renvoie leur
    // nombre.
    public async Task<int> DeleteEndedPausesAsync(CancellationToken cancellationToken = default)
    {
        return await suggestionRepository.DeleteIgnoredBeforeAsync(clock.GetUtcNow().UtcDateTime - SuggestionRules.IgnoredPause, cancellationToken);
    }

    // Calcule les stratégies de ce mois, le mois évalué que l'appelant vient de lire, et le mesure, si ce n'est pas encore fait.
    // Renvoie vrai si le mois vient d'être calculé. Un calcul que d'autres requêtes empêchent à chaque essai sera refait plus tard.
    public async Task<bool> CalculateAsync(Guid userId, DateOnly month, CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(
            () => PrepareCalculationAsync(userId, month, clock.GetUtcNow().UtcDateTime, cancellationToken),
            false,
            cancellationToken);
    }

    // Un passage du calcul. Le verrou des stratégies de l'utilisateur est lu d'abord, puis sa ligne, et tous deux sont écrits avec
    // le mois calculé, en vérifiant leur version : si une autre lecture calcule le même mois au même instant, un seul des deux
    // enregistrements passe, et l'autre trouve le mois déjà noté. Une réponse à une stratégie enregistrée entre-temps, qui écrit
    // le verrou des stratégies, fait aussi refaire le calcul : une stratégie acceptée à cet instant est mesurée.
    private async Task<PreparedChanges<bool>> PrepareCalculationAsync(Guid userId, DateOnly month, DateTime now, CancellationToken cancellationToken = default)
    {
        if (!await suggestionRepository.ReadStrategiesLockAsync(userId, cancellationToken))
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        var user = await suggestionRepository.FindUserAsync(userId, cancellationToken);
        if (user == null || (user.LastSuggestionMonth is DateOnly notedMonth && notedMonth >= month))
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        // Sans aucune opération, rien ne peut être évalué : le mois sera calculé quand la banque aura donné ses opérations.
        var earliestDate = await transactionRepository.FindEarliestDateAsync(userId, null, cancellationToken);
        if (earliestDate is not DateOnly firstDate)
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        var suggestions = await suggestionRepository.FindAllAsync(userId, cancellationToken);
        var pausedSuggestions = new List<SavingsSuggestion>();

        foreach (var suggestion in suggestions)
        {
            if (suggestion.Status == SuggestionStatus.Proposed && suggestion.Month < month)
            {
                suggestionRepository.PrepareDeletion(suggestion);
            }
            else if (suggestion.Status == SuggestionStatus.Ignored && suggestion.StatusChangedAt is DateTime ignoredAt)
            {
                if (SuggestionRules.IsPaused(ignoredAt, now))
                {
                    pausedSuggestions.Add(suggestion);
                }
                else
                {
                    suggestionRepository.PrepareDeletion(suggestion);
                }
            }
        }

        var averageStart = month.AddMonths(-ChartRules.AverageMonthCount);
        var monthEnd = month.AddMonths(1).AddDays(-1);
        var totals = await transactionRepository.SumByCategoryAndMonthAsync(userId, averageStart, monthEnd, null, cancellationToken);

        await PrepareRealizedSavingsAsync(userId, month, suggestions, totals, cancellationToken);

        var proposedCount = 0;

        foreach (var suggestion in FindNewSuggestions(userId, month, firstDate, totals))
        {
            var isPaused = pausedSuggestions.Any(paused => paused.Rule == suggestion.Rule && paused.CategoryId == suggestion.CategoryId);
            var alreadyExists = suggestions.Any(existing =>
                existing.Rule == suggestion.Rule
                && existing.CategoryId == suggestion.CategoryId
                && existing.Month == suggestion.Month);

            if (!isPaused && !alreadyExists)
            {
                suggestionRepository.PrepareSuggestion(suggestion);
                proposedCount = proposedCount + 1;
            }
        }

        // Une seule alerte par mois, quand le calcul propose au moins une stratégie (GR Stratégies). Le mois n'est calculé
        // qu'une fois : de deux calculs simultanés, le second bute sur l'index unique de l'alerte, relit, et trouve le mois noté.
        if (proposedCount > 0)
        {
            await alertPreparation.TryPrepareAsync(Alert.ForSuggestions(userId, month, now), cancellationToken);
        }

        user.NoteSuggestionMonth(month);
        suggestionRepository.PrepareStrategiesLockCheck(userId);

        return PreparedChanges<bool>.SaveThenReturn(true);
    }

    // Mesure ce mois pour chaque stratégie acceptée dont il est un des 3 mois qui suivent le mois évalué, et qui ne l'a pas
    // encore été (GR Stratégies, DD §7). Un mois sans aucune opération de l'utilisateur n'est pas mesuré : sans données, il ne
    // prouverait aucune économie, par exemple quand la banque est déconnectée.
    private async Task PrepareRealizedSavingsAsync(
        Guid userId,
        DateOnly month,
        List<SavingsSuggestion> suggestions,
        List<CategoryMonthTotal> totals,
        CancellationToken cancellationToken = default)
    {
        var monthTotals = totals.Where(total => total.Year == month.Year && total.Month == month.Month).ToList();
        if (monthTotals.Count == 0)
        {
            return;
        }

        var measured = await suggestionRepository.FindRealizedSavingsAsync(userId, cancellationToken);

        foreach (var suggestion in suggestions)
        {
            if (!suggestion.IsMeasurable()
                || !SuggestionRules.IsMeasuredMonth(suggestion.Month, month)
                || measured.Any(saving => saving.SuggestionId == suggestion.Id && saving.Month == month)
                || suggestion.ReferenceInCents is not long referenceInCents)
            {
                continue;
            }

            int amountInCents;

            if (suggestion.Rule == SuggestionRule.CategoryOverrun)
            {
                var monthNetInCents = monthTotals.Where(total => total.CategoryId == suggestion.CategoryId).Sum(total => total.NetInCents);
                amountInCents = SuggestionRules.FindOverrunRealizedSavings(referenceInCents, monthNetInCents, suggestion.MonthlySavingsInCents);
            }
            else
            {
                amountInCents = SuggestionRules.FindSavingsRealizedSavings(
                    referenceInCents,
                    monthTotals.Sum(total => ChartRules.IncomeOf(total.NetInCents)),
                    monthTotals.Sum(total => ChartRules.ExpenseOf(total.NetInCents)),
                    suggestion.MonthlySavingsInCents);
            }

            suggestionRepository.PrepareRealizedSaving(new RealizedSaving(suggestion, month, amountInCents));
        }
    }

    // Applique les deux règles au mois évalué (GR Stratégies), chacune avec la référence de ce mois. Le dépassement d'une
    // catégorie demande 3 mois complets d'historique avant ce mois, et l'épargne du mois demande que tout le mois soit connu :
    // la première opération date de son premier jour ou d'avant.
    private static List<SavingsSuggestion> FindNewSuggestions(Guid userId, DateOnly month, DateOnly firstDate, List<CategoryMonthTotal> totals)
    {
        var averageStart = month.AddMonths(-ChartRules.AverageMonthCount);
        var suggestions = new List<SavingsSuggestion>();

        if (firstDate <= averageStart)
        {
            foreach (var categoryId in totals.Select(total => total.CategoryId).Distinct())
            {
                var monthNetInCents = SumNet(totals, categoryId, month, true);
                var previousMonthsNetInCents = SumNet(totals, categoryId, month, false);

                if (SuggestionRules.FindCategoryOverrunSavings(monthNetInCents, previousMonthsNetInCents) is int overrunSavings)
                {
                    suggestions.Add(new SavingsSuggestion(
                        SuggestionRule.CategoryOverrun, month, overrunSavings, SuggestionRules.FindOverrunReference(monthNetInCents), userId, categoryId));
                }
            }
        }

        if (firstDate <= month)
        {
            long incomeInCents = 0;
            long expenseInCents = 0;

            foreach (var total in totals.Where(total => total.Year == month.Year && total.Month == month.Month))
            {
                incomeInCents = incomeInCents + ChartRules.IncomeOf(total.NetInCents);
                expenseInCents = expenseInCents + ChartRules.ExpenseOf(total.NetInCents);
            }

            if (SuggestionRules.FindMissingSavings(incomeInCents, expenseInCents) is int missingSavings)
            {
                suggestions.Add(new SavingsSuggestion(
                    SuggestionRule.InsufficientSavings, month, missingSavings, SuggestionRules.FindSavingsReference(incomeInCents, expenseInCents), userId, null));
            }
        }

        return suggestions;
    }

    // Additionne le total net de la catégorie sur le mois évalué, ou sur les 3 mois d'avant.
    private static long SumNet(List<CategoryMonthTotal> totals, Guid categoryId, DateOnly month, bool isEvaluatedMonth)
    {
        return totals
            .Where(total =>
                total.CategoryId == categoryId
                && (total.Year == month.Year && total.Month == month.Month) == isEvaluatedMonth)
            .Sum(total => total.NetInCents);
    }
}
