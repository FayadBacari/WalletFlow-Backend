using WalletFlow.Application.Notifications;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Application;

// Crée les cas d'utilisation des stratégies d'économies avec une fausse base et une fausse horloge, pour un utilisateur qui a
// ses 8 catégories par défaut, sans compte bancaire et sans opération. L'horloge marque le 5 novembre 2026 à midi,
// sauf si le test la veut plus tôt : le mois évalué est octobre 2026, et sa moyenne porte sur juillet, août et septembre.
public class SuggestionServices
{
    public static readonly DateOnly October = new DateOnly(2026, 10, 1);
    public static readonly DateOnly September = new DateOnly(2026, 9, 1);
    public static readonly DateOnly July = new DateOnly(2026, 7, 1);

    public BankServices Bank { get; } = new BankServices();
    public FakeSuggestionRepository Suggestions { get; }
    public FakeDatabaseUnitOfWork UnitOfWork { get; }
    public User User { get; }

    // Garde le compte de l'utilisateur dans la fausse base, relie les fausses bases à la fausse unité de travail, et avance
    // l'horloge des tests, qui marque le 4 novembre, de ce nombre de jours : par défaut jusqu'au 5, où octobre est calculé.
    public SuggestionServices(int daysAfterNovember4 = 1)
    {
        Bank.Clock.Advance(TimeSpan.FromDays(daysAfterNovember4));
        User = new User { Id = Bank.UserId, Email = "suggestions@exemple.test", PasswordHash = "empreinte-de-test", IsEmailConfirmed = true };
        Suggestions = new FakeSuggestionRepository { Transactions = Bank.Transactions };
        Suggestions.SavedUsers.Add(User);
        UnitOfWork = new FakeDatabaseUnitOfWork(Suggestions, Bank.Categories, Bank.Alerts, Bank.EmailRequests);
    }

    // Les fausses alertes et la fausse file d'e-mails, les mêmes que celles des connexions bancaires.
    public FakeAlertRepository Alerts => Bank.Alerts;
    public FakeEmailRequestRepository EmailRequests => Bank.EmailRequests;

    // L'identifiant de l'utilisateur des tests.
    public Guid UserId => User.Id;

    // L'heure de l'horloge des tests.
    public DateTime Now => Bank.Now;

    // Crée le service qui calcule les stratégies.
    public SuggestionCalculationService CreateCalculation()
    {
        return new SuggestionCalculationService(
            Suggestions,
            Bank.Transactions,
            new AlertPreparation(Alerts, EmailRequests),
            new DatabaseChangesSavingService(UnitOfWork),
            Bank.Clock);
    }

    // Crée le service qui liste les stratégies.
    public SuggestionListService CreateList()
    {
        return new SuggestionListService(CreateCalculation(), Suggestions, Bank.Categories);
    }

    // Fait comme la tâche horaire, qui calcule le mois évalué de l'utilisateur, puis lit sa liste.
    public async Task<SuggestionList> CalculateThenListAsync()
    {
        var calculation = CreateCalculation();
        await calculation.CalculateAsync(UserId, calculation.FindEvaluatedMonth());

        return await CreateList().ListAsync(UserId);
    }

    // Crée le service qui accepte une stratégie. Les alertes de budget qui suivent un nouveau budget passent par les fausses
    // bases des connexions bancaires.
    public SuggestionAcceptanceService CreateAcceptance()
    {
        return new SuggestionAcceptanceService(
            Suggestions,
            Bank.Categories,
            Bank.CreateBudgetAlerts(),
            new DatabaseChangesSavingService(UnitOfWork),
            Bank.Clock);
    }

    // Crée le service qui ignore une stratégie.
    public SuggestionDismissalService CreateDismissal()
    {
        return new SuggestionDismissalService(Suggestions, new DatabaseChangesSavingService(UnitOfWork), Bank.Clock);
    }

    // Donne à l'utilisateur, ou à un autre, un compte bancaire avec ce solde, dans sa propre connexion.
    public BankAccount AddBankAccount(int balanceInCents, Guid? userId = null)
    {
        var connection = new BankConnection
        {
            ExternalConnectionId = "session-" + Guid.NewGuid(),
            BankName = "Banque de test",
            AuthorizationExpiresAt = Now.AddDays(100),
            UserId = userId ?? UserId
        };
        var account = new BankAccount
        {
            ExternalAccountId = "compte-" + Guid.NewGuid(),
            Name = "Compte courant",
            BalanceInCents = balanceInCents,
            BalanceUpdatedAt = Now,
            BankConnectionId = connection.Id
        };
        Bank.Repository.SavedConnections.Add(connection);
        Bank.Repository.SavedAccounts.Add(account);

        return account;
    }

    // Garde une opération de ce compte dans la catégorie de l'utilisateur qui porte ce nom.
    public BankTransaction SaveTransaction(BankAccount account, string categoryName, DateOnly date, int amountInCents)
    {
        return Bank.SaveTransaction(account, categoryName, date, amountInCents);
    }

    // Fait commencer l'historique le 30 juin, juste avant les 3 mois de la moyenne : un centime reçu dans « Autres »,
    // qui n'entre dans aucun des mois calculés. Juillet, août, septembre et octobre sont alors connus en entier.
    public void StartHistoryBeforeJuly(BankAccount account)
    {
        SaveTransaction(account, "Autres", July.AddDays(-1), 1);
    }

    // Garde une dépense de ce montant, en centimes, le 10 de chaque mois de juillet à octobre, dans la catégorie.
    // Le premier montant est celui de juillet, le dernier celui d'octobre.
    public void SaveMonthlyExpenses(BankAccount account, string categoryName, params int[] amountsInCents)
    {
        for (var index = 0; index < amountsInCents.Length; index++)
        {
            SaveTransaction(account, categoryName, July.AddMonths(index).AddDays(9), -amountsInCents[index]);
        }
    }

    // Donne la catégorie de l'utilisateur des tests qui porte ce nom.
    public Category CategoryNamed(string name)
    {
        return Bank.CategoryNamed(name);
    }

    // Garde directement une stratégie de l'utilisateur, ou d'un autre utilisateur. Sa référence, le montant du mois évalué à
    // partir duquel ses économies se mesurent, est absente si le test ne la donne pas, comme pour une stratégie d'avant sa
    // colonne.
    public SavingsSuggestion SaveSuggestion(
        SuggestionRule rule,
        DateOnly month,
        int savingsInCents,
        SuggestionStatus status = SuggestionStatus.Proposed,
        Guid? categoryId = null,
        DateTime? statusChangedAt = null,
        Guid? userId = null,
        long? referenceInCents = null)
    {
        var suggestion = new SavingsSuggestion
        {
            Rule = rule,
            Month = month,
            MonthlySavingsInCents = savingsInCents,
            ReferenceInCents = referenceInCents,
            Status = status,
            StatusChangedAt = statusChangedAt,
            UserId = userId ?? UserId,
            CategoryId = categoryId
        };
        Suggestions.SavedSuggestions.Add(suggestion);

        return suggestion;
    }

    // Garde directement une économie réalisée par cette stratégie pendant ce mois.
    public RealizedSaving SaveRealizedSaving(SavingsSuggestion suggestion, DateOnly month, int amountInCents)
    {
        var saving = new RealizedSaving { SuggestionId = suggestion.Id, Month = month, AmountInCents = amountInCents };
        Suggestions.SavedRealizedSavings.Add(saving);

        return saving;
    }

    // Donne les stratégies gardées de l'utilisateur, pour vérifier ce que la base contient.
    public List<SavingsSuggestion> SavedSuggestionsOfUser()
    {
        return Suggestions.SavedSuggestions.Where(suggestion => suggestion.UserId == UserId).ToList();
    }
}
