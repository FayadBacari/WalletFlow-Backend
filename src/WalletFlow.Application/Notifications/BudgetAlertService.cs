using WalletFlow.Application.Categories;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Transactions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.NotificationsAndSupport;

namespace WalletFlow.Application.Notifications;

// Cas d'utilisation : après tout ce qui change les dépenses du mois ou un budget, vérifie les seuils de budget de l'utilisateur
// (GR Dépenses) : 80 %, puis 100 %, une alerte par catégorie, par mois et par seuil. Seul le mois en cours, à Paris, compte.
// Quand une opération fait passer les deux seuils d'un coup, seul l'e-mail des 100 % part : celui des 80 % est noté comme passé.
// La vérification a ses propres transactions, juste après l'enregistrement du changement, et relit les dépenses en base :
// de deux changements simultanés, le dernier vérifié voit les deux, et aucune alerte ne manque. Si le serveur s'arrête entre
// les deux, l'alerte part au prochain changement du mois.
public class BudgetAlertService
{
    private readonly ICategoryRepository categoryRepository;
    private readonly ITransactionRepository transactionRepository;
    private readonly IAlertRepository alertRepository;
    private readonly AlertPreparation alertPreparation;
    private readonly DatabaseChangesSavingService savingService;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux catégories, aux opérations et aux alertes, la préparation des alertes, l'enregistrement avec réessai,
    // et l'horloge qui donne le mois en cours.
    public BudgetAlertService(
        ICategoryRepository categoryRepository,
        ITransactionRepository transactionRepository,
        IAlertRepository alertRepository,
        AlertPreparation alertPreparation,
        DatabaseChangesSavingService savingService,
        TimeProvider clock)
    {
        this.categoryRepository = categoryRepository;
        this.transactionRepository = transactionRepository;
        this.alertRepository = alertRepository;
        this.alertPreparation = alertPreparation;
        this.savingService = savingService;
        this.clock = clock;
    }

    // Vérifie les budgets de l'utilisateur, et enregistre les alertes des seuils atteints ce mois-ci, avec leurs e-mails.
    // Renvoie le nombre d'e-mails mis dans la file. Les budgets, les dépenses et les alertes sont lus une seule fois ; puis chaque
    // alerte qui manque est enregistrée dans sa propre transaction : l'index unique des alertes est alors le seul verrou disputé,
    // et deux vérifications simultanées ne s'attendent jamais l'une l'autre en boucle. Une alerte que d'autres requêtes empêchent
    // à chaque essai sera vérifiée de nouveau au prochain changement.
    public async Task<int> CheckAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var month = AlertRules.FindBudgetMonth(UsersCalendar.FindToday(now));
        var emailCount = 0;

        foreach (var missingAlert in await FindMissingAlertsAsync(userId, month, now.UtcDateTime, cancellationToken))
        {
            var outcome = await savingService.SaveWithRetriesAsync(
                () => PrepareAlertAsync(userId, month, missingAlert, cancellationToken),
                SaveOutcome.NotSaved,
                cancellationToken);

            if (outcome == SaveOutcome.SavedWithEmail)
            {
                emailCount = emailCount + 1;
            }
        }

        return emailCount;
    }

    // Lit les budgets, les dépenses du mois et les alertes déjà parties, et donne les alertes qui manquent, dans l'ordre où elles
    // partent. Pour une catégorie à 100 %, l'alerte des 100 % passe avant celle des 80 % : l'e-mail qui compte part, et les 80 %
    // sont ensuite notés sans e-mail.
    private async Task<List<MissingAlert>> FindMissingAlertsAsync(Guid userId, DateOnly month, DateTime now, CancellationToken cancellationToken = default)
    {
        var missingAlerts = new List<MissingAlert>();

        if (!await alertRepository.IsEnabledAsync(userId, AlertKind.BudgetReached, cancellationToken))
        {
            return missingAlerts;
        }

        var budgetedCategories = (await categoryRepository.FindAllAsync(userId, cancellationToken))
            .Where(category => category.MonthlyBudgetInCents != null)
            .ToList();

        if (budgetedCategories.Count == 0)
        {
            return missingAlerts;
        }

        var totals = await transactionRepository.SumByCategoryAndMonthAsync(userId, month, month.AddMonths(1).AddDays(-1), null, cancellationToken);
        var sentAlerts = await alertRepository.FindBudgetAlertsAsync(userId, month, cancellationToken);

        foreach (var category in budgetedCategories)
        {
            if (category.MonthlyBudgetInCents is not int budgetInCents)
            {
                continue;
            }

            var monthNetInCents = totals
                .Where(total => total.CategoryId == category.Id)
                .Sum(total => total.NetInCents);
            var reachedThreshold = AlertRules.FindReachedBudgetThreshold(monthNetInCents, budgetInCents);
            var hasFirstAlert = HasAlert(sentAlerts, category.Id, AlertRules.FirstBudgetThreshold);
            var hasFullAlert = HasAlert(sentAlerts, category.Id, AlertRules.FullBudgetThreshold);

            if (reachedThreshold == AlertRules.FullBudgetThreshold)
            {
                if (!hasFullAlert)
                {
                    missingAlerts.Add(new MissingAlert(Alert.ForBudget(userId, category.Id, month, AlertRules.FullBudgetThreshold, now), true));
                }

                // Après l'e-mail des 100 %, celui des 80 % n'apprendrait rien : il est noté comme passé, sans e-mail.
                if (!hasFirstAlert)
                {
                    missingAlerts.Add(new MissingAlert(Alert.ForBudget(userId, category.Id, month, AlertRules.FirstBudgetThreshold, now), false));
                }
            }
            else if (reachedThreshold == AlertRules.FirstBudgetThreshold && !hasFirstAlert)
            {
                missingAlerts.Add(new MissingAlert(Alert.ForBudget(userId, category.Id, month, AlertRules.FirstBudgetThreshold, now), true));
            }
        }

        return missingAlerts;
    }

    // Un passage : prépare cette alerte, sauf si une autre vérification l'a enregistrée depuis la lecture. Une autre vérification
    // qui enregistre la même alerte au même instant fait échouer celle-ci sur l'index unique : le passage suivant la trouve partie.
    private async Task<PreparedChanges<SaveOutcome>> PrepareAlertAsync(Guid userId, DateOnly month, MissingAlert missingAlert, CancellationToken cancellationToken = default)
    {
        var sentAlerts = await alertRepository.FindBudgetAlertsAsync(userId, month, cancellationToken);

        if (HasAlert(sentAlerts, missingAlert.Alert.CategoryId!.Value, missingAlert.Alert.Threshold!.Value))
        {
            return PreparedChanges<SaveOutcome>.NothingToSave(SaveOutcome.NotSaved);
        }

        if (missingAlert.SendsEmail)
        {
            alertPreparation.PrepareWithEmail(missingAlert.Alert);
            return PreparedChanges<SaveOutcome>.SaveThenReturn(SaveOutcome.SavedWithEmail);
        }

        alertPreparation.PrepareWithoutEmail(missingAlert.Alert);
        return PreparedChanges<SaveOutcome>.SaveThenReturn(SaveOutcome.SavedWithoutEmail);
    }

    // Renvoie vrai si l'alerte de ce seuil est déjà partie pour cette catégorie.
    private static bool HasAlert(List<Alert> sentAlerts, Guid categoryId, short threshold)
    {
        return sentAlerts.Any(alert => alert.CategoryId == categoryId && alert.Threshold == threshold);
    }

    // Une alerte qui manque, et si elle part avec son e-mail.
    private sealed record MissingAlert(Alert Alert, bool SendsEmail);

    // Ce que l'enregistrement d'une alerte a donné.
    private enum SaveOutcome
    {
        NotSaved,          // déjà partie, ou d'autres requêtes l'empêchent à chaque essai
        SavedWithEmail,    // l'alerte, avec son e-mail
        SavedWithoutEmail  // le seuil des 80 % noté comme passé, après celui des 100 %
    }
}
