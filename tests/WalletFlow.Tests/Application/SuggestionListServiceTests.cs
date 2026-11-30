using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using static WalletFlow.Tests.Application.SuggestionServices;

namespace WalletFlow.Tests.Application;

// Vérifie le calcul, la mesure et la liste des stratégies d'économies (GR Stratégies, DD §7, §8, §11 et §12), avec une fausse
// base. Chaque test calcule d'abord le mois comme la tâche horaire, puis lit la liste. Le 5 novembre 2026, le mois évalué est
// octobre ; sa moyenne porte sur juillet, août et septembre.
public class SuggestionListServiceTests
{
    private readonly SuggestionServices services = new SuggestionServices();

    // Calcule le mois de l'utilisateur des tests comme la tâche horaire, puis lit sa liste.
    private async Task<SuggestionList> CalculateThenListAsync()
    {
        return await services.CalculateThenListAsync();
    }

    // SS §6 : la lecture ne fait que lire. Avant le passage de la tâche horaire, la liste d'octobre est vide, et rien n'est
    // écrit : ni stratégie, ni mois noté, ni alerte.
    [Fact]
    public async Task ReadingTheListWritesNothing()
    {
        var account = services.AddBankAccount(50_000);
        services.SaveTransaction(account, "Alimentation", October, -1_000);

        var list = await services.CreateList().ListAsync(services.UserId);

        Assert.Equal(October, list.Month);
        Assert.Empty(list.Suggestions);
        Assert.Empty(services.SavedSuggestionsOfUser());
        Assert.Null(services.User.LastSuggestionMonth);
        Assert.Equal(0, services.UnitOfWork.CommittedTransactionCount);
        Assert.Empty(services.EmailRequests.SavedRequests);
    }

    // Donne la seule stratégie de cette règle dans la liste.
    private static SuggestionView OnlyOf(SuggestionList list, SuggestionRule rule)
    {
        return list.Suggestions.Single(view => view.Rule == rule);
    }

    // Donne un compte dont octobre est connu en entier, du 1er : 1 000 € reçus le 1er, 950 € dépensés le 2. L'épargne de
    // 50 € manque 150 € pour atteindre 20 % : la règle de l'épargne propose 150 €, avec une référence de 50 €.
    private BankAccount AddLowSavingsOctober()
    {
        var account = services.AddBankAccount(0);
        services.SaveTransaction(account, "Revenus", October, 100_000);
        services.SaveTransaction(account, "Logement", October.AddDays(1), -95_000);

        return account;
    }

    // Garde une stratégie de septembre acceptée : un dépassement dans « Alimentation », 200 € dépensés et 50 € à économiser.
    private SavingsSuggestion SaveAcceptedSeptemberOverrun()
    {
        return services.SaveSuggestion(
            SuggestionRule.CategoryOverrun,
            September,
            5_000,
            SuggestionStatus.Accepted,
            services.CategoryNamed("Alimentation").Id,
            services.Now.AddDays(-30),
            referenceInCents: 20_000);
    }

    // Sans aucune opération, rien n'est évalué ni noté : le mois sera calculé quand la banque aura donné ses opérations.
    [Fact]
    public async Task NothingIsCalculatedBeforeTheFirstTransaction()
    {
        services.AddBankAccount(100_000);

        var list = await CalculateThenListAsync();

        Assert.Equal(October, list.Month);
        Assert.Empty(list.Suggestions);
        Assert.Null(services.User.LastSuggestionMonth);
        Assert.Empty(services.SavedSuggestionsOfUser());
    }

    // Règle 1 : Alimentation dépense 100 € par mois en juillet, août et septembre, puis 130 € en octobre.
    // Transport dépense 120 € en octobre pour la même moyenne : 20 % pile ne suffit pas.
    [Fact]
    public async Task CategorySpendingMoreThanTwentyPercentAboveItsAverageIsProposed()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        services.SaveMonthlyExpenses(account, "Alimentation", 10_000, 10_000, 10_000, 13_000);
        services.SaveMonthlyExpenses(account, "Transport", 10_000, 10_000, 10_000, 12_000);

        var list = await CalculateThenListAsync();

        var overrun = OnlyOf(list, SuggestionRule.CategoryOverrun);
        Assert.Equal(services.CategoryNamed("Alimentation").Id, overrun.CategoryId);
        Assert.Equal("Alimentation", overrun.CategoryName);
        Assert.Equal(October, overrun.Month);
        Assert.Equal(3_000, overrun.MonthlySavingsInCents);
        Assert.Equal(10_000, overrun.ProposedBudgetInCents);
        Assert.Equal(13_000, services.SavedSuggestionsOfUser().Single(saved => saved.Id == overrun.Id).ReferenceInCents);
        Assert.Equal(October, services.User.LastSuggestionMonth);
    }

    // Une catégorie de revenus, ou jamais utilisée avant octobre, ne déclenche rien, même avec une grosse dépense.
    [Fact]
    public async Task OnlySpendingCategoriesCanOverrun()
    {
        var account = services.AddBankAccount(0);
        services.SaveTransaction(account, "Alimentation", July, -1_000);
        foreach (var month in new[] { July, July.AddMonths(1), July.AddMonths(2) })
        {
            services.SaveTransaction(account, "Revenus", month.AddDays(2), 200_000);
        }
        services.SaveTransaction(account, "Revenus", October.AddDays(2), -5_000);
        services.SaveTransaction(account, "Loisirs", October.AddDays(5), -50_000);

        var list = await CalculateThenListAsync();

        Assert.DoesNotContain(list.Suggestions, view => view.Rule == SuggestionRule.CategoryOverrun);
    }

    // Le dépassement demande 3 mois complets avant octobre : une première opération le 2 juillet ne suffit pas.
    [Fact]
    public async Task OverrunNeedsThreeFullMonthsOfHistory()
    {
        var account = services.AddBankAccount(0);
        services.SaveTransaction(account, "Alimentation", July.AddDays(1), -10_000);
        services.SaveTransaction(account, "Alimentation", July.AddMonths(1), -10_000);
        services.SaveTransaction(account, "Alimentation", July.AddMonths(2), -10_000);
        services.SaveTransaction(account, "Alimentation", October, -50_000);

        var list = await CalculateThenListAsync();

        Assert.DoesNotContain(list.Suggestions, view => view.Rule == SuggestionRule.CategoryOverrun);
        Assert.Equal(October, services.User.LastSuggestionMonth);
    }

    // L'ancienne règle de l'argent disponible n'existe plus : de l'argent sur le compte ne propose rien (GR Stratégies).
    [Fact]
    public async Task MoneyOnTheAccountProposesNothing()
    {
        var account = services.AddBankAccount(100_000);
        services.SaveTransaction(account, "Alimentation", October, -1_000);

        var list = await CalculateThenListAsync();

        Assert.Empty(list.Suggestions);
        Assert.Equal(October, services.User.LastSuggestionMonth);
    }

    // Règle 2 : 2 000 € de revenus et 1 700 € de dépenses en octobre : l'épargne de 300 € manque 100 € pour atteindre 20 %.
    // Les catégories comptent pour leur total net, comme dans les graphiques : un remboursement réduit sa dépense.
    [Fact]
    public async Task SavingsBelowTwentyPercentOfIncomeAreProposed()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        services.SaveTransaction(account, "Revenus", October.AddDays(1), 200_000);
        services.SaveTransaction(account, "Logement", October.AddDays(2), -150_000);
        services.SaveTransaction(account, "Santé", October.AddDays(3), -25_000);
        services.SaveTransaction(account, "Santé", October.AddDays(8), 5_000);

        var list = await CalculateThenListAsync();

        var savings = OnlyOf(list, SuggestionRule.InsufficientSavings);
        Assert.Equal(10_000, savings.MonthlySavingsInCents);
        Assert.Null(savings.ProposedBudgetInCents);
        Assert.Equal(30_000, services.SavedSuggestionsOfUser().Single(saved => saved.Id == savings.Id).ReferenceInCents);
    }

    // 20 % pile d'épargne, un mois sans revenus, ou un mois dont le début n'est pas connu : la règle 2 ne propose rien.
    [Theory]
    [InlineData(200_000, -160_000, 0)]
    [InlineData(0, -160_000, 0)]
    [InlineData(200_000, -190_000, 1)]
    public async Task SavingsRuleNeedsIncomeAndAFullMonth(int incomeInCents, int expenseInCents, int firstDayOffset)
    {
        var account = services.AddBankAccount(0);
        if (incomeInCents > 0)
        {
            services.SaveTransaction(account, "Revenus", October.AddDays(firstDayOffset), incomeInCents);
        }
        services.SaveTransaction(account, "Logement", October.AddDays(firstDayOffset + 1), expenseInCents);

        var list = await CalculateThenListAsync();

        Assert.DoesNotContain(list.Suggestions, view => view.Rule == SuggestionRule.InsufficientSavings);
    }

    // Un transfert entre deux comptes ne compte ni comme revenu ni comme dépense (GR Comptes).
    [Fact]
    public async Task TransfersNeverCountInTheRules()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        services.SaveTransaction(account, "Revenus", October.AddDays(1), 200_000);
        services.SaveTransaction(account, "Logement", October.AddDays(2), -160_000);
        services.Bank.SaveTransaction(account, "Autres", October.AddDays(3), -50_000, isInternalTransfer: true);

        var list = await CalculateThenListAsync();

        Assert.DoesNotContain(list.Suggestions, view => view.Rule == SuggestionRule.InsufficientSavings);
    }

    // Les stratégies d'un mois ne sont calculées qu'une fois : des opérations que la banque transmet ensuite ne créent rien de
    // plus, et la stratégie déjà calculée garde son montant.
    [Fact]
    public async Task MonthIsCalculatedOnlyOnce()
    {
        var account = AddLowSavingsOctober();
        await CalculateThenListAsync();

        services.StartHistoryBeforeJuly(account);
        services.SaveMonthlyExpenses(account, "Transport", 10_000, 10_000, 10_000, 50_000);
        var list = await CalculateThenListAsync();

        Assert.Equal(15_000, OnlyOf(list, SuggestionRule.InsufficientSavings).MonthlySavingsInCents);
        Assert.Single(list.Suggestions);
        Assert.Single(services.SavedSuggestionsOfUser());
    }

    // Au calcul d'octobre : les stratégies de septembre sans réponse sont effacées, comme une stratégie ignorée il y a plus
    // de 30 jours. Une stratégie acceptée reste, comme une stratégie ignorée il y a moins de 30 jours.
    [Fact]
    public async Task NewMonthClearsWhatIsNoLongerNeeded()
    {
        var account = services.AddBankAccount(0);
        services.SaveTransaction(account, "Alimentation", October, -1_000);
        var oldProposal = services.SaveSuggestion(SuggestionRule.CategoryOverrun, September, 4_000, categoryId: services.CategoryNamed("Loisirs").Id);
        var accepted = services.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 2_000, SuggestionStatus.Accepted, statusChangedAt: services.Now.AddDays(-40));
        var oldIgnored = services.SaveSuggestion(SuggestionRule.InsufficientSavings, September.AddMonths(-1), 3_000, SuggestionStatus.Ignored, statusChangedAt: services.Now.AddDays(-30));
        var recentIgnored = services.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 3_000, SuggestionStatus.Ignored, statusChangedAt: services.Now.AddDays(-29));

        await CalculateThenListAsync();

        var savedIds = services.SavedSuggestionsOfUser().Select(suggestion => suggestion.Id).ToList();
        Assert.DoesNotContain(oldProposal.Id, savedIds);
        Assert.DoesNotContain(oldIgnored.Id, savedIds);
        Assert.Contains(accepted.Id, savedIds);
        Assert.Contains(recentIgnored.Id, savedIds);
    }

    // Une stratégie ignorée il y a moins de 30 jours met en pause sa règle, et pour un dépassement sa seule catégorie :
    // Transport et l'autre règle restent proposés.
    [Fact]
    public async Task IgnoredSuggestionPausesOnlyItsRuleAndCategory()
    {
        var account = services.AddBankAccount(100_000);
        services.StartHistoryBeforeJuly(account);
        services.SaveMonthlyExpenses(account, "Alimentation", 10_000, 10_000, 10_000, 20_000);
        services.SaveMonthlyExpenses(account, "Transport", 10_000, 10_000, 10_000, 20_000);
        services.SaveTransaction(account, "Revenus", October.AddDays(1), 45_000);
        services.SaveSuggestion(SuggestionRule.CategoryOverrun, September, 5_000, SuggestionStatus.Ignored, services.CategoryNamed("Alimentation").Id, services.Now.AddDays(-10));

        var list = await CalculateThenListAsync();

        Assert.Equal(services.CategoryNamed("Transport").Id, OnlyOf(list, SuggestionRule.CategoryOverrun).CategoryId);
        Assert.Single(list.Suggestions, view => view.Rule == SuggestionRule.InsufficientSavings);
    }

    // Une règle sans catégorie ignorée il y a moins de 30 jours ne propose rien de nouveau.
    [Fact]
    public async Task IgnoredRuleWithoutCategoryIsPaused()
    {
        AddLowSavingsOctober();
        services.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 5_000, SuggestionStatus.Ignored, statusChangedAt: services.Now.AddDays(-29));

        var list = await CalculateThenListAsync();

        Assert.Empty(list.Suggestions);
    }

    // La liste ne montre que les stratégies proposées d'octobre de l'utilisateur, les plus grosses économies d'abord, avec le
    // budget proposé d'un dépassement. Une stratégie d'un autre, déjà répondue, ou retirée avec sa catégorie n'y est jamais
    // (SS §4).
    [Fact]
    public async Task ListShowsOnlyTheUsersProposalsOfTheMonth()
    {
        var account = services.AddBankAccount(0);
        services.SaveTransaction(account, "Alimentation", October, -1_000);
        services.User.NoteSuggestionMonth(October);
        var small = services.SaveSuggestion(SuggestionRule.InsufficientSavings, October, 1_000, referenceInCents: 40_000);
        var big = services.SaveSuggestion(SuggestionRule.CategoryOverrun, October, 9_000, categoryId: services.CategoryNamed("Transport").Id, referenceInCents: 30_000);
        services.SaveSuggestion(SuggestionRule.CategoryOverrun, October, 5_000, SuggestionStatus.Accepted, services.CategoryNamed("Loisirs").Id, services.Now);
        services.SaveSuggestion(SuggestionRule.CategoryOverrun, October, 8_000, referenceInCents: 30_000);
        services.SaveSuggestion(SuggestionRule.InsufficientSavings, October, 7_000, userId: Guid.NewGuid());

        var list = await CalculateThenListAsync();

        Assert.Equal(new List<Guid> { big.Id, small.Id }, list.Suggestions.Select(view => view.Id).ToList());
        Assert.Equal("Transport", list.Suggestions[0].CategoryName);
        Assert.Equal(21_000, list.Suggestions[0].ProposedBudgetInCents);
        Assert.Null(list.Suggestions[1].CategoryName);
        Assert.Null(list.Suggestions[1].ProposedBudgetInCents);
    }

    // DD §11 : les économies réalisées additionnent celles des stratégies acceptées de l'utilisateur, même quand la catégorie
    // d'un dépassement a été supprimée depuis (GR Stratégies), mais jamais celles d'un autre utilisateur.
    [Fact]
    public async Task SavedMoneyCountsOnlyTheUsersAcceptedStrategies()
    {
        var accepted = services.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 4_000, SuggestionStatus.Accepted, statusChangedAt: services.Now, referenceInCents: 5_000);
        var withoutCategory = services.SaveSuggestion(SuggestionRule.CategoryOverrun, September, 4_000, SuggestionStatus.Accepted, statusChangedAt: services.Now, referenceInCents: 20_000);
        var ofOther = services.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 4_000, SuggestionStatus.Accepted, statusChangedAt: services.Now, userId: Guid.NewGuid(), referenceInCents: 5_000);
        services.SaveRealizedSaving(accepted, October, 2_500);
        services.SaveRealizedSaving(accepted, October.AddMonths(1), 100);
        services.SaveRealizedSaving(withoutCategory, October, 700);
        services.SaveRealizedSaving(ofOther, October, 9_000);

        var list = await CalculateThenListAsync();

        Assert.Equal(3_300, list.SavedInCents);
    }

    // DD §7 : le calcul d'octobre mesure chaque stratégie acceptée de septembre. Le dépassement de 200 € dépense 170 € en
    // octobre : 30 € économisés. L'épargne de septembre valait 50 € ; octobre épargne 120 € : 70 € de plus, sous les 100 € de
    // la stratégie.
    [Fact]
    public async Task AcceptedStrategiesAreMeasuredInTheMonthsThatFollow()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        var overrun = SaveAcceptedSeptemberOverrun();
        var savings = services.SaveSuggestion(
            SuggestionRule.InsufficientSavings, September, 10_000, SuggestionStatus.Accepted, statusChangedAt: services.Now.AddDays(-30), referenceInCents: 5_000);
        services.SaveTransaction(account, "Revenus", October, 100_000);
        services.SaveTransaction(account, "Logement", October.AddDays(1), -71_000);
        services.SaveTransaction(account, "Alimentation", October.AddDays(9), -17_000);

        var list = await CalculateThenListAsync();

        Assert.Equal(3_000, Assert.Single(services.Suggestions.SavedRealizedSavings, saving => saving.SuggestionId == overrun.Id && saving.Month == October).AmountInCents);
        Assert.Equal(7_000, Assert.Single(services.Suggestions.SavedRealizedSavings, saving => saving.SuggestionId == savings.Id && saving.Month == October).AmountInCents);
        Assert.Equal(10_000, list.SavedInCents);
    }

    // GR Stratégies : l'économie d'un mois va de 0 à celle de la stratégie. Dépenser plus que la référence n'économise rien,
    // sans rien retirer ; dépenser bien moins n'économise pas plus que promis ; ne rien dépenser dans la catégorie un mois où
    // d'autres opérations existent économise tout.
    [Theory]
    [InlineData(25_000, 0)]
    [InlineData(20_000, 0)]
    [InlineData(17_000, 3_000)]
    [InlineData(15_000, 5_000)]
    [InlineData(1_000, 5_000)]
    [InlineData(0, 5_000)]
    public async Task RealizedSavingGoesFromZeroToTheStrategy(int octoberExpenseInCents, int savedInCents)
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        var overrun = SaveAcceptedSeptemberOverrun();
        services.SaveTransaction(account, "Logement", October.AddDays(1), -1_000);
        if (octoberExpenseInCents > 0)
        {
            services.SaveTransaction(account, "Alimentation", October.AddDays(9), -octoberExpenseInCents);
        }

        await CalculateThenListAsync();

        var saving = Assert.Single(services.Suggestions.SavedRealizedSavings);
        Assert.Equal(overrun.Id, saving.SuggestionId);
        Assert.Equal(October, saving.Month);
        Assert.Equal(savedInCents, saving.AmountInCents);
    }

    // Un mois sans aucune opération n'est pas mesuré : sans données, par exemple une banque déconnectée, il ne prouverait
    // aucune économie. Le mois est tout de même calculé, et ne sera pas mesuré plus tard.
    [Fact]
    public async Task MonthWithoutOperationsIsNotMeasured()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        SaveAcceptedSeptemberOverrun();

        await CalculateThenListAsync();

        Assert.Empty(services.Suggestions.SavedRealizedSavings);
        Assert.Equal(October, services.User.LastSuggestionMonth);
    }

    // Seuls les 3 mois qui suivent le mois évalué d'une stratégie se mesurent : octobre l'est pour celle de juillet, plus pour
    // celle de juin.
    [Fact]
    public async Task OnlyTheThreeFollowingMonthsAreMeasured()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        services.SaveSuggestion(
            SuggestionRule.CategoryOverrun, July.AddMonths(-1), 5_000, SuggestionStatus.Accepted, services.CategoryNamed("Alimentation").Id, services.Now.AddDays(-120), referenceInCents: 20_000);
        var july = services.SaveSuggestion(
            SuggestionRule.CategoryOverrun, July, 5_000, SuggestionStatus.Accepted, services.CategoryNamed("Transport").Id, services.Now.AddDays(-90), referenceInCents: 20_000);
        services.SaveTransaction(account, "Logement", October.AddDays(1), -1_000);

        await CalculateThenListAsync();

        var saving = Assert.Single(services.Suggestions.SavedRealizedSavings);
        Assert.Equal(july.Id, saving.SuggestionId);
        Assert.Equal(5_000, saving.AmountInCents);
    }

    // Une stratégie sans réponse, ignorée, sans référence (d'avant sa colonne), ou un dépassement dont la catégorie a été
    // supprimée ne se mesure pas.
    [Fact]
    public async Task OnlyMeasurableStrategiesAreMeasured()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        var food = services.CategoryNamed("Alimentation").Id;
        services.SaveSuggestion(SuggestionRule.CategoryOverrun, September, 5_000, SuggestionStatus.Accepted, statusChangedAt: services.Now, referenceInCents: 20_000);
        services.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 5_000, SuggestionStatus.Accepted, statusChangedAt: services.Now);
        services.SaveSuggestion(SuggestionRule.CategoryOverrun, September, 5_000, SuggestionStatus.Ignored, food, services.Now.AddDays(-10), referenceInCents: 20_000);
        services.SaveSuggestion(SuggestionRule.CategoryOverrun, September, 5_000, categoryId: services.CategoryNamed("Transport").Id, referenceInCents: 20_000);
        services.SaveTransaction(account, "Logement", October.AddDays(1), -1_000);

        await CalculateThenListAsync();

        Assert.Empty(services.Suggestions.SavedRealizedSavings);
    }

    // Un mois déjà mesuré ne l'est jamais une seconde fois, même si son calcul n'a pas été noté : la clé primaire le
    // refuserait à chaque essai, et le mois ne serait jamais noté.
    [Fact]
    public async Task MeasuredMonthIsNotMeasuredAgain()
    {
        var account = services.AddBankAccount(0);
        services.StartHistoryBeforeJuly(account);
        var overrun = SaveAcceptedSeptemberOverrun();
        services.SaveRealizedSaving(overrun, October, 1_234);
        services.SaveTransaction(account, "Alimentation", October.AddDays(9), -1_000);

        await CalculateThenListAsync();

        Assert.Equal(1_234, Assert.Single(services.Suggestions.SavedRealizedSavings).AmountInCents);
        Assert.Equal(October, services.User.LastSuggestionMonth);
    }

    // Une autre lecture calcule octobre juste avant l'enregistrement : le passage suivant trouve le mois déjà noté,
    // et ne crée rien en double.
    [Fact]
    public async Task CalculationSavedMeanwhileIsNotRepeated()
    {
        AddLowSavingsOctober();
        SavingsSuggestion? savedByOther = null;
        services.Suggestions.OtherRequestBeforeSave = () =>
        {
            services.User.NoteSuggestionMonth(October);
            savedByOther = services.SaveSuggestion(SuggestionRule.InsufficientSavings, October, 15_000, referenceInCents: 5_000);
        };

        var list = await CalculateThenListAsync();

        Assert.Equal(savedByOther!.Id, Assert.Single(list.Suggestions).Id);
        Assert.Single(services.SavedSuggestionsOfUser());
    }

    // Du 1er au 4 novembre, octobre n'est pas encore calculé : la liste montre toujours septembre, déjà calculé.
    // Le 5, octobre est calculé, et la stratégie de septembre restée sans réponse est effacée.
    [Fact]
    public async Task OctoberIsCalculatedOnTheFifth()
    {
        var early = new SuggestionServices(0);
        var account = early.AddBankAccount(0);
        early.SaveTransaction(account, "Revenus", October, 100_000);
        early.SaveTransaction(account, "Logement", October.AddDays(1), -95_000);
        early.User.NoteSuggestionMonth(September);
        var september = early.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 4_000);

        var onFourth = await early.CalculateThenListAsync();
        early.Bank.Clock.Advance(TimeSpan.FromDays(1));
        var onFifth = await early.CalculateThenListAsync();

        Assert.Equal(September, onFourth.Month);
        Assert.Equal(september.Id, Assert.Single(onFourth.Suggestions).Id);
        Assert.Equal(October, onFifth.Month);
        Assert.Equal(SuggestionRule.InsufficientSavings, Assert.Single(onFifth.Suggestions).Rule);
        Assert.Equal(October, Assert.Single(early.SavedSuggestionsOfUser()).Month);
        Assert.Equal(October, early.User.LastSuggestionMonth);
    }

    // Sans opération, le calcul n'a pas lieu : une ancienne stratégie sans réponse, restée d'un mois d'avant, n'est pas montrée.
    // La liste ne montre que le mois évalué.
    [Fact]
    public async Task ListNeverShowsAnotherMonth()
    {
        services.AddBankAccount(100_000);
        services.SaveSuggestion(SuggestionRule.InsufficientSavings, September, 4_000);

        var list = await CalculateThenListAsync();

        Assert.Empty(list.Suggestions);
        Assert.Single(services.SavedSuggestionsOfUser());
    }

    // Une stratégie d'octobre déjà enregistrée alors que le mois n'est pas noté n'est jamais créée une seconde fois :
    // l'index unique la refuserait à chaque essai, et le mois ne serait jamais noté.
    [Fact]
    public async Task SuggestionAlreadySavedIsNotCreatedAgain()
    {
        AddLowSavingsOctober();
        var existing = services.SaveSuggestion(SuggestionRule.InsufficientSavings, October, 15_000, referenceInCents: 5_000);

        var list = await CalculateThenListAsync();

        Assert.Equal(existing.Id, Assert.Single(list.Suggestions).Id);
        Assert.Single(services.SavedSuggestionsOfUser());
        Assert.Equal(October, services.User.LastSuggestionMonth);
    }

    // Une stratégie acceptée par une autre requête juste avant l'enregistrement a écrit le verrou des stratégies : le calcul
    // est refait, garde la stratégie au lieu de l'effacer comme restée sans réponse, et la mesure. Septembre proposait 50 €
    // d'économie sur 200 € ; octobre dépense 160 € : 40 € économisés.
    [Fact]
    public async Task AnswerSavedMeanwhileMakesTheCalculationRedo()
    {
        var account = services.AddBankAccount(0);
        services.SaveTransaction(account, "Alimentation", October.AddDays(9), -16_000);
        var strategy = services.SaveSuggestion(
            SuggestionRule.CategoryOverrun, September, 5_000, categoryId: services.CategoryNamed("Alimentation").Id, referenceInCents: 20_000);
        services.Suggestions.OtherRequestBeforeSave = () => strategy.Accept(services.Now);

        await CalculateThenListAsync();

        Assert.Contains(strategy, services.SavedSuggestionsOfUser());
        Assert.Equal(SuggestionStatus.Accepted, strategy.Status);
        Assert.Equal(4_000, Assert.Single(services.Suggestions.SavedRealizedSavings).AmountInCents);
    }

    // Des conflits passagers ne perdent pas le calcul : il est refait et enregistré une seule fois. S'ils ne cessent pas,
    // rien n'est noté, et le passage suivant de la tâche calculera le mois.
    [Fact]
    public async Task ConflictsDelayTheCalculationWithoutLosingIt()
    {
        AddLowSavingsOctober();
        services.Suggestions.Conflicts = 100;

        var blocked = await CalculateThenListAsync();
        services.Suggestions.Conflicts = 3;
        var calculated = await CalculateThenListAsync();

        Assert.Empty(blocked.Suggestions);
        Assert.Single(calculated.Suggestions);
        Assert.Single(services.SavedSuggestionsOfUser());
        Assert.Equal(October, services.User.LastSuggestionMonth);
    }
}
