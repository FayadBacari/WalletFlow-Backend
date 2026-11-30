using Microsoft.EntityFrameworkCore;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence;
using static WalletFlow.Tests.Infrastructure.BankTestRows;

namespace WalletFlow.Tests.Infrastructure;

// Les lignes d'un compte, une de chaque sorte, pour vérifier ce que son fichier contient, ce qu'un autre compte n'y voit pas,
// et ce que son effacement emporte (GR Compte, GR Suppression).
public sealed record FullAccountRows(
    User Account,
    BankConnection Connection,
    BankAccount BankAccount,
    List<BankTransaction> Transactions,
    List<Category> Categories,
    Category Leisure,
    SavingsSuggestion Suggestion,
    RealizedSaving Saving,
    Alert Alert,
    SupportRequest Request,
    SupportResponse Response)
{
    // Enregistre un compte avec une ligne de chaque sorte : son nom, son canal, une banque et deux opérations, ses catégories et
    // un budget, une règle, une stratégie acceptée et son économie réalisée, une alerte coupée et une envoyée, une demande de
    // support et sa réponse.
    public static async Task<FullAccountRows> SaveAsync(WalletFlowDatabaseContext databaseContext, string email, string stableId)
    {
        var savedAccount = await SaveAccountAsync(databaseContext, email);
        var (connection, bankAccount) = await SaveConnectionAsync(databaseContext, savedAccount.Id, stableId);
        var account = await databaseContext.Users.SingleAsync(user => user.Id == savedAccount.Id);
        account.ReplaceName("Durand", "Alice");
        account.ChangeNotificationChannel(NotificationChannel.EmailAndPhone);
        var categories = await databaseContext.Categories.Where(category => category.UserId == account.Id).ToListAsync();
        var leisure = categories.First(category => !category.IsOtherCategory);
        leisure.ReplaceMonthlyBudget(20_000);
        var transfer = CreateTransaction(bankAccount.Id, leisure.Id, stableId + "-virement", "VIR VERS LIVRET", -5000, new DateOnly(2026, 11, 3));
        transfer.MarkAsInternalTransfer(true);
        var transactions = new List<BankTransaction> { transfer, CreateTransaction(bankAccount.Id, leisure.Id, stableId + "-carte") };
        var suggestion = new SavingsSuggestion
        {
            Rule = SuggestionRule.CategoryOverrun,
            Month = new DateOnly(2026, 10, 1),
            MonthlySavingsInCents = 2500,
            ReferenceInCents = 12_500,
            Status = SuggestionStatus.Accepted,
            StatusChangedAt = Now.AddDays(-2),
            UserId = account.Id,
            CategoryId = leisure.Id
        };
        var saving = new RealizedSaving { SuggestionId = suggestion.Id, Month = new DateOnly(2026, 11, 1), AmountInCents = 1_500 };
        var budgetType = await databaseContext.AlertTypes.AsNoTracking().SingleAsync(type => type.Kind == AlertKind.BudgetReached);
        var alert = Alert.ForSuggestions(account.Id, new DateOnly(2026, 10, 1), Now);
        var request = SupportRequest.FromUser(account.Id, "Où sont mes stratégies ?", Now.AddDays(-3));
        var response = SupportResponse.Create(request.Id, "Dans l'onglet des stratégies.", Now.AddDays(-2));

        databaseContext.BankTransactions.AddRange(transactions);
        databaseContext.CategorizationRules.Add(new CategorizationRule { Label = "CB CARREFOUR", CategoryId = leisure.Id, UserId = leisure.UserId });
        databaseContext.SavingsSuggestions.Add(suggestion);
        databaseContext.RealizedSavings.Add(saving);
        databaseContext.AlertPreferences.Add(AlertPreference.Create(account.Id, budgetType, false));
        databaseContext.Alerts.Add(alert);
        databaseContext.SupportRequests.Add(request);
        databaseContext.SupportResponses.Add(response);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();

        return new FullAccountRows(account, connection, bankAccount, transactions, categories, leisure, suggestion, saving, alert, request, response);
    }
}
