using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using static WalletFlow.Tests.Application.SuggestionServices;

namespace WalletFlow.Tests.Application;

// Vérifie l'alerte « nouvelle stratégie d'économies » (GR Stratégies, DD §9.3) : une seule par mois, quand le calcul du mois
// propose au moins une stratégie, et le calcul que fait la tâche de fond. Le 5 novembre 2026, le mois évalué est octobre.
public class SuggestionAlertsTests
{
    private readonly SuggestionServices services = new SuggestionServices();

    // Les e-mails d'alerte mis dans la file.
    private List<EmailRequest> QueuedAlertEmails()
    {
        return services.EmailRequests.SavedRequests.Where(request => request.Type == EmailRequestType.Alert).ToList();
    }

    // Donne à l'utilisateur un octobre connu en entier où il épargne trop peu : 1 000 € reçus le 1er, 950 € dépensés le 2.
    // La règle de l'épargne propose une stratégie.
    private void GiveLowSavings()
    {
        var account = services.AddBankAccount(0);
        services.SaveTransaction(account, "Revenus", October, 100_000);
        services.SaveTransaction(account, "Logement", October.AddDays(1), -95_000);
    }

    [Fact]
    public async Task CalculationThatProposesASuggestionSendsOneAlertForTheMonth()
    {
        GiveLowSavings();

        await services.CalculateThenListAsync();

        var alert = Assert.Single(services.Alerts.AlertsOf(services.UserId));
        var email = Assert.Single(QueuedAlertEmails());
        Assert.Equal(AlertKind.NewSuggestion, alert.Kind);
        Assert.Equal(October, alert.Month);
        Assert.Equal(services.Now, alert.CreatedAt);
        Assert.Equal(alert.Id, email.AlertId);
        Assert.Single(services.SavedSuggestionsOfUser());
    }

    // Le mois n'est calculé qu'une fois : un second passage de la tâche, puis la lecture, n'envoient aucune autre alerte.
    [Fact]
    public async Task SecondPassSendsNoOtherAlert()
    {
        GiveLowSavings();
        await services.CalculateThenListAsync();

        await services.CalculateThenListAsync();

        Assert.Single(services.Alerts.SavedAlerts);
        Assert.Single(QueuedAlertEmails());
    }

    // Un autre calcul du même mois s'enregistre juste avant celui-ci, avec son alerte : celui-ci échoue, relit,
    // trouve le mois noté, et n'enregistre ni stratégie ni seconde alerte.
    [Fact]
    public async Task SimultaneousCalculationOfTheSameMonthSendsOneAlert()
    {
        GiveLowSavings();
        var otherAlert = Alert.ForSuggestions(services.UserId, October, services.Now);
        services.Suggestions.OtherRequestBeforeSave = () =>
        {
            services.User.NoteSuggestionMonth(October);
            services.Alerts.SavedAlerts.Add(otherAlert);
        };

        await services.CalculateThenListAsync();

        Assert.Equal(otherAlert, Assert.Single(services.Alerts.SavedAlerts));
        Assert.Empty(QueuedAlertEmails());
        Assert.Empty(services.SavedSuggestionsOfUser());
    }

    // Le mois n'a ni revenu ni historique : le calcul ne propose rien, et rien ne part.
    [Fact]
    public async Task CalculationThatProposesNothingSendsNoAlert()
    {
        var account = services.AddBankAccount(10_000);
        services.SaveTransaction(account, "Alimentation", October.AddDays(4), -1_000);

        await services.CalculateThenListAsync();

        Assert.Equal(October, services.User.LastSuggestionMonth);
        Assert.Empty(services.SavedSuggestionsOfUser());
        Assert.Empty(services.Alerts.SavedAlerts);
        Assert.Empty(QueuedAlertEmails());
    }

    // Une stratégie ignorée met sa règle en pause : rien n'est proposé, donc rien n'est annoncé.
    [Fact]
    public async Task PausedRuleProposesNothingAndSendsNoAlert()
    {
        GiveLowSavings();
        services.SaveSuggestion(
            SuggestionRule.InsufficientSavings,
            October.AddMonths(-1),
            5_000,
            SuggestionStatus.Ignored,
            statusChangedAt: services.Now.AddDays(-3));

        await services.CalculateThenListAsync();

        Assert.Empty(services.Alerts.SavedAlerts);
    }

    // DD §9.3 : les stratégies sont calculées, mais l'alerte désactivée n'est pas créée.
    [Fact]
    public async Task DisabledSuggestionAlertIsNotCreated()
    {
        GiveLowSavings();
        var suggestionType = services.Alerts.SavedTypes.Single(type => type.Kind == AlertKind.NewSuggestion);
        services.Alerts.SavedPreferences.Add(AlertPreference.Create(services.UserId, suggestionType, false));

        await services.CalculateThenListAsync();

        Assert.Single(services.SavedSuggestionsOfUser());
        Assert.Empty(services.Alerts.SavedAlerts);
        Assert.Empty(QueuedAlertEmails());
    }

    // Les stratégies, le mois noté, l'alerte et son e-mail partent ensemble, ou rien.
    [Fact]
    public async Task CalculationIsNotKeptWhenItsAlertCannotBeQueued()
    {
        GiveLowSavings();
        services.EmailRequests.IsDown = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => services.CreateCalculation().CalculateAsync(services.UserId, October));

        Assert.Null(services.User.LastSuggestionMonth);
        Assert.Empty(services.SavedSuggestionsOfUser());
        Assert.Empty(services.Alerts.SavedAlerts);
    }

    // La tâche de fond calcule le mois sans que l'utilisateur ouvre l'application, et n'a plus rien à faire ensuite.
    [Fact]
    public async Task BackgroundCalculationSendsTheAlertWithoutAnyRead()
    {
        GiveLowSavings();
        var calculation = services.CreateCalculation();

        var dueUsers = await calculation.FindUsersToCalculateAsync(October, null, 100);
        var isCalculated = await calculation.CalculateAsync(services.UserId, October);
        var dueUsersAfter = await calculation.FindUsersToCalculateAsync(October, null, 100);

        Assert.Equal(services.UserId, Assert.Single(dueUsers));
        Assert.True(isCalculated);
        Assert.Empty(dueUsersAfter);
        Assert.Single(QueuedAlertEmails());
    }

    // Seuls les comptes confirmés, hors suppression, qui ont au moins une opération et un mois à calculer attendent la tâche
    // de fond, dans l'ordre de leur identifiant, à partir de celui qui suit le dernier lu.
    [Fact]
    public async Task BackgroundTaskFindsOnlyConfirmedAccountsWithTransactionsInIdOrder()
    {
        GiveLowSavings();
        var unconfirmed = AddUser(isEmailConfirmed: false, withTransaction: true);
        AddUser(isEmailConfirmed: true, withTransaction: false);
        var alreadyCalculated = AddUser(isEmailConfirmed: true, withTransaction: true);
        alreadyCalculated.NoteSuggestionMonth(October);
        var deleting = AddUser(isEmailConfirmed: true, withTransaction: true);
        deleting.RequestDeletion(services.Now);
        var other = AddUser(isEmailConfirmed: true, withTransaction: true);
        var calculation = services.CreateCalculation();

        var dueUsers = await calculation.FindUsersToCalculateAsync(October, null, 100);
        var afterFirst = await calculation.FindUsersToCalculateAsync(October, dueUsers[0], 100);
        var firstOnly = await calculation.FindUsersToCalculateAsync(October, null, 1);

        var expected = new List<Guid> { services.UserId, other.Id }.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();
        Assert.Equal(expected, dueUsers);
        Assert.Equal(expected.Skip(1).ToList(), afterFirst);
        Assert.Equal(expected.Take(1).ToList(), firstOnly);
        Assert.DoesNotContain(unconfirmed.Id, dueUsers);
        Assert.DoesNotContain(deleting.Id, dueUsers);
    }

    // Garde un autre compte, avec une opération d'octobre si le test le demande.
    private User AddUser(bool isEmailConfirmed, bool withTransaction)
    {
        var user = new User { Email = Guid.NewGuid().ToString("N") + "@exemple.test", PasswordHash = "empreinte-de-test", IsEmailConfirmed = isEmailConfirmed };
        services.Suggestions.SavedUsers.Add(user);
        services.Bank.Categories.SavedCategories.AddRange(DefaultCategories.CreateForUser(user.Id));

        if (withTransaction)
        {
            var account = services.AddBankAccount(1_000, user.Id);
            services.Bank.Transactions.SavedTransactions.Add(new BankTransaction
            {
                ExternalTransactionId = "autre-" + Guid.NewGuid(),
                TransactionDate = October.AddDays(4),
                Label = "OPERATION DE TEST",
                AmountInCents = -100,
                BankAccountId = account.Id,
                CategoryId = services.Bank.Categories.SavedCategories.First(category => category.UserId == user.Id).Id
            });
        }

        return user;
    }
}
