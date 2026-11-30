using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.Suggestions;
using static WalletFlow.Tests.Application.SuggestionServices;

namespace WalletFlow.Tests.Application;

// Vérifie l'acceptation et l'ignorance d'une stratégie d'économies (GR Stratégies, SS §4 et §5, DD §8), avec une fausse base.
// L'utilisateur a un dépassement proposé pour octobre dans « Alimentation » : 500 € dépensés, 100 € à économiser par mois,
// et donc un budget proposé de 400 €, sa moyenne des 3 mois d'avant. La catégorie n'a pas encore de budget.
public class SuggestionAnswerServicesTests
{
    private const int ProposedBudget = 40_000;

    private readonly SuggestionServices services = new SuggestionServices();
    private readonly Category food;
    private readonly SavingsSuggestion suggestion;

    // Prépare la catégorie et la stratégie.
    public SuggestionAnswerServicesTests()
    {
        food = services.CategoryNamed("Alimentation");
        suggestion = services.SaveSuggestion(
            SuggestionRule.CategoryOverrun, October, 10_000, categoryId: food.Id, referenceInCents: 50_000);
    }

    // Accepte la stratégie des tests, ou celle-ci, en demandant ou non le budget proposé.
    private async Task<SuggestionAcceptanceResult> AcceptAsync(bool setsBudget, Guid? suggestionId = null)
    {
        return await services.CreateAcceptance().AcceptAsync(services.UserId, suggestionId ?? suggestion.Id, setsBudget);
    }

    // Ignore la stratégie des tests, ou celle-ci.
    private async Task<SuggestionDismissalResult> DismissAsync(Guid? suggestionId = null)
    {
        return await services.CreateDismissal().DismissAsync(services.UserId, suggestionId ?? suggestion.Id);
    }

    // Accepter sans le budget date la réponse, et ne change rien d'autre : la catégorie garde son budget.
    [Fact]
    public async Task AcceptingWithoutBudgetOnlyAnswers()
    {
        var result = await AcceptAsync(false);

        Assert.Null(Assert.IsType<SuggestionAcceptanceResult.Accepted>(result).BudgetInCents);
        Assert.Equal(SuggestionStatus.Accepted, suggestion.Status);
        Assert.Equal(services.Now, suggestion.StatusChangedAt);
        Assert.Null(food.MonthlyBudgetInCents);
        Assert.Equal(services.UserId, Assert.Single(services.Suggestions.CommittedLockChecks));
    }

    // GR Stratégies : accepter avec le budget fixe celui de la catégorie à la moyenne des 3 mois, en même temps que la réponse.
    [Fact]
    public async Task AcceptingWithBudgetSetsTheAverage()
    {
        var result = await AcceptAsync(true);

        Assert.Equal(ProposedBudget, Assert.IsType<SuggestionAcceptanceResult.Accepted>(result).BudgetInCents);
        Assert.Equal(ProposedBudget, food.MonthlyBudgetInCents);
        Assert.Equal(SuggestionStatus.Accepted, suggestion.Status);
    }

    // Un budget qui remplace un budget plus large le remplace vraiment : ce n'est pas un minimum.
    [Fact]
    public async Task ProposedBudgetReplacesTheCurrentOne()
    {
        food.ReplaceMonthlyBudget(90_000);

        await AcceptAsync(true);

        Assert.Equal(ProposedBudget, food.MonthlyBudgetInCents);
    }

    // GR Notif : un nouveau budget déjà atteint par les dépenses du mois en cours fait partir ses alertes, comme tout
    // changement de budget. Novembre a déjà 330 € de dépenses dans « Alimentation » : 80 % du budget de 400 € sont atteints,
    // pas le budget entier.
    [Fact]
    public async Task NewBudgetAlreadyReachedSendsItsAlert()
    {
        var account = services.AddBankAccount(100_000);
        services.SaveTransaction(account, "Alimentation", new DateOnly(2026, 11, 2), -33_000);

        await AcceptAsync(true);

        var alert = Assert.Single(services.Alerts.SavedAlerts, saved => saved.Kind == AlertKind.BudgetReached);
        Assert.Equal(food.Id, alert.CategoryId);
        Assert.Equal((short)80, alert.Threshold);
    }

    // Accepter sans budget ne vérifie aucun budget : aucune alerte ne part, même si la catégorie en a un déjà atteint.
    [Fact]
    public async Task AcceptingWithoutBudgetSendsNoBudgetAlert()
    {
        food.ReplaceMonthlyBudget(10_000);
        var account = services.AddBankAccount(100_000);
        services.SaveTransaction(account, "Alimentation", new DateOnly(2026, 11, 2), -42_000);

        await AcceptAsync(false);

        Assert.DoesNotContain(services.Alerts.SavedAlerts, saved => saved.Kind == AlertKind.BudgetReached);
    }

    // Une stratégie d'épargne, un dépassement d'avant la référence, ou une moyenne qui n'est pas un budget permis ne proposent
    // aucun budget : le demander ne change rien, et la stratégie reste proposée. L'accepter seule reste possible.
    [Fact]
    public async Task StrategyWithoutProposedBudgetRefusesTheBudget()
    {
        var savings = services.SaveSuggestion(SuggestionRule.InsufficientSavings, October, 5_000, referenceInCents: 20_000);
        var withoutReference = services.SaveSuggestion(SuggestionRule.CategoryOverrun, October, 10_000, categoryId: services.CategoryNamed("Transport").Id);
        var zeroAverage = services.SaveSuggestion(
            SuggestionRule.CategoryOverrun, October, 10_000, categoryId: services.CategoryNamed("Loisirs").Id, referenceInCents: 10_000);

        foreach (var strategy in new[] { savings, withoutReference, zeroAverage })
        {
            Assert.IsType<SuggestionAcceptanceResult.NoProposedBudget>(await AcceptAsync(true, strategy.Id));
            Assert.Equal(SuggestionStatus.Proposed, strategy.Status);
            Assert.IsType<SuggestionAcceptanceResult.Accepted>(await AcceptAsync(false, strategy.Id));
        }

        Assert.All(services.Bank.Categories.SavedCategories, category => Assert.Null(category.MonthlyBudgetInCents));
    }

    // SS §4 : la stratégie d'un autre, une stratégie inconnue, ou un dépassement retiré avec sa catégorie n'est jamais trouvé.
    [Fact]
    public async Task SuggestionOfAnotherOrWithdrawnIsNotFound()
    {
        var ofOther = services.SaveSuggestion(SuggestionRule.InsufficientSavings, October, 30_000, userId: Guid.NewGuid());
        var withdrawn = services.SaveSuggestion(SuggestionRule.CategoryOverrun, October, 30_000, referenceInCents: 90_000);

        foreach (var suggestionId in new[] { ofOther.Id, withdrawn.Id, Guid.NewGuid() })
        {
            Assert.IsType<SuggestionAcceptanceResult.NotFound>(await AcceptAsync(false, suggestionId));
            Assert.IsType<SuggestionAcceptanceResult.NotFound>(await AcceptAsync(true, suggestionId));
            Assert.IsType<SuggestionDismissalResult.NotFound>(await DismissAsync(suggestionId));
        }

        Assert.Equal(SuggestionStatus.Proposed, ofOther.Status);
        Assert.Equal(SuggestionStatus.Proposed, withdrawn.Status);
    }

    // Une catégorie supprimée par une autre requête juste avant l'enregistrement : la stratégie n'a plus de budget à donner.
    // Rien n'est accepté, et le passage suivant trouve la catégorie partie (SS §5).
    [Fact]
    public async Task CategoryDeletedMeanwhileAcceptsNothing()
    {
        services.Bank.Categories.DeleteReadCategoryBeforeSave = true;

        Assert.IsType<SuggestionAcceptanceResult.NotFound>(await AcceptAsync(true));

        Assert.DoesNotContain(food, services.Bank.Categories.SavedCategories);
        Assert.Equal(SuggestionStatus.Proposed, suggestion.Status);
        Assert.Empty(services.Suggestions.CommittedLockChecks);
    }

    // Une stratégie acceptée ou ignorée ne change plus, et son budget n'est jamais redonné.
    [Fact]
    public async Task AnsweredSuggestionNeverChanges()
    {
        Assert.IsType<SuggestionAcceptanceResult.Accepted>(await AcceptAsync(false));
        food.ReplaceMonthlyBudget(70_000);

        Assert.IsType<SuggestionAcceptanceResult.AlreadyAnswered>(await AcceptAsync(true));
        Assert.IsType<SuggestionDismissalResult.AlreadyAnswered>(await DismissAsync());
        Assert.Equal(SuggestionStatus.Accepted, suggestion.Status);
        Assert.Equal(70_000, food.MonthlyBudgetInCents);
    }

    // Ignorer date la réponse, ne touche à aucun budget, et la stratégie ne peut plus être acceptée.
    [Fact]
    public async Task DismissingDatesTheAnswerWithoutTouchingTheBudget()
    {
        Assert.IsType<SuggestionDismissalResult.Dismissed>(await DismissAsync());

        Assert.Equal(SuggestionStatus.Ignored, suggestion.Status);
        Assert.Equal(services.Now, suggestion.StatusChangedAt);
        Assert.Null(food.MonthlyBudgetInCents);
        Assert.IsType<SuggestionAcceptanceResult.AlreadyAnswered>(await AcceptAsync(true));
        Assert.IsType<SuggestionDismissalResult.AlreadyAnswered>(await DismissAsync());
    }

    // SS §5 : un second clic sur « accepter » enregistré juste avant celui-ci ne donne qu'une seule réponse, et le budget que
    // ce clic préparait est oublié avec lui.
    [Fact]
    public async Task DoubleClickAnswersOnce()
    {
        services.Suggestions.OtherRequestBeforeSave = () => suggestion.Accept(services.Now);

        Assert.IsType<SuggestionAcceptanceResult.AlreadyAnswered>(await AcceptAsync(true));

        Assert.Equal(SuggestionStatus.Accepted, suggestion.Status);
        Assert.Null(food.MonthlyBudgetInCents);
    }

    // « Ignorer » enregistré juste avant « accepter » l'emporte : aucun budget ne change. L'inverse aussi.
    [Fact]
    public async Task OnlyOneOfAcceptAndIgnoreWins()
    {
        services.Suggestions.OtherRequestBeforeSave = () => suggestion.Ignore(services.Now);

        Assert.IsType<SuggestionAcceptanceResult.AlreadyAnswered>(await AcceptAsync(true));
        Assert.Equal(SuggestionStatus.Ignored, suggestion.Status);
        Assert.Null(food.MonthlyBudgetInCents);

        var other = services.SaveSuggestion(SuggestionRule.InsufficientSavings, October, 5_000, referenceInCents: 20_000);
        services.Suggestions.OtherRequestBeforeSave = () => other.Accept(services.Now);

        Assert.IsType<SuggestionDismissalResult.AlreadyAnswered>(await DismissAsync(other.Id));
        Assert.Equal(SuggestionStatus.Accepted, other.Status);
    }

    // Des conflits qui ne cessent pas : rien n'est enregistré, ni la réponse ni le budget, et la stratégie reste proposée.
    [Fact]
    public async Task EndlessConflictsSaveNothing()
    {
        services.Suggestions.Conflicts = 100;

        Assert.IsType<SuggestionAcceptanceResult.NotSaved>(await AcceptAsync(true));
        Assert.IsType<SuggestionDismissalResult.NotSaved>(await DismissAsync());
        Assert.Equal(SuggestionStatus.Proposed, suggestion.Status);
        Assert.Null(suggestion.StatusChangedAt);
        Assert.Null(food.MonthlyBudgetInCents);
    }

    // Un compte effacé entre-temps : son verrou ne se lit plus, et rien n'est enregistré.
    [Fact]
    public async Task ErasedAccountSavesNothing()
    {
        services.Suggestions.SavedUsers.Clear();

        Assert.IsType<SuggestionAcceptanceResult.NotSaved>(await AcceptAsync(true));
        Assert.IsType<SuggestionDismissalResult.NotSaved>(await DismissAsync());
        Assert.Equal(SuggestionStatus.Proposed, suggestion.Status);
        Assert.Null(food.MonthlyBudgetInCents);
    }
}
