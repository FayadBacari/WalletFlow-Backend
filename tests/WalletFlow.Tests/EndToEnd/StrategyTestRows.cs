using Microsoft.EntityFrameworkCore;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Tests.Infrastructure;

namespace WalletFlow.Tests.EndToEnd;

// Écrit dans la vraie base de test les opérations qui donnent, pour un mois évalué, les deux stratégies d'économies
// (GR Stratégies). L'historique commence la veille des 3 mois de la moyenne, par un centime reçu dans « Autres ».
// « Alimentation » dépense 100 € le 10 de chacun de ces 3 mois, puis 130 € le 10 du mois évalué : un dépassement de 30 €,
// avec un budget proposé de 100 €. Le mois évalué reçoit 2 000 € dès son premier jour et paie 1 700 € de loyer : son épargne
// de 170 € manque 230 € pour atteindre 20 %.
public static class StrategyTestRows
{
    public const int OverrunSavings = 3_000;
    public const int ProposedBudget = 10_000;
    public const int MissingSavings = 23_000;

    // Enregistre une connexion de cet utilisateur, son compte bancaire et ces opérations. Ses catégories par défaut doivent
    // déjà exister.
    public static async Task SaveMonthWithStrategiesAsync(Guid userId, DateOnly month)
    {
        await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
        var categories = await databaseContext.Categories.AsNoTracking().Where(row => row.UserId == userId).ToListAsync();
        var connection = new BankConnection
        {
            ExternalConnectionId = "connexion-" + Guid.NewGuid(),
            BankName = "Banque de test",
            AuthorizationExpiresAt = DateTime.UtcNow.AddDays(180),
            UserId = userId
        };
        var bankAccount = new BankAccount
        {
            ExternalAccountId = "compte-" + Guid.NewGuid(),
            Name = "Compte courant",
            BalanceInCents = 100_000,
            BalanceUpdatedAt = DateTime.UtcNow,
            BankConnectionId = connection.Id
        };
        var averageStart = month.AddMonths(-3);
        var transactions = new List<BankTransaction>
        {
            CreateTransaction(bankAccount.Id, categories, "Autres", "HISTORIQUE", 1, averageStart.AddDays(-1)),
            CreateTransaction(bankAccount.Id, categories, "Revenus", "SALAIRE", 200_000, month),
            CreateTransaction(bankAccount.Id, categories, "Logement", "LOYER", -170_000, month.AddDays(4)),
            CreateTransaction(bankAccount.Id, categories, "Alimentation", "CB MARCHE", -13_000, month.AddDays(9)),
        };

        for (var index = 0; index < 3; index++)
        {
            transactions.Add(CreateTransaction(bankAccount.Id, categories, "Alimentation", "CB MARCHE", -10_000, averageStart.AddMonths(index).AddDays(9)));
        }

        databaseContext.AddRange(connection, bankAccount);
        databaseContext.BankTransactions.AddRange(transactions);
        await databaseContext.SaveChangesAsync();
    }

    // Crée une opération de ce compte dans la catégorie de ce nom, avec un identifiant de banque unique.
    private static BankTransaction CreateTransaction(Guid accountId, List<Category> categories, string categoryName, string label, int amountInCents, DateOnly date)
    {
        var categoryId = categories.Single(category => category.Name == categoryName).Id;

        return BankTestRows.CreateTransaction(accountId, categoryId, "operation-" + Guid.NewGuid(), label, amountInCents, date);
    }
}
