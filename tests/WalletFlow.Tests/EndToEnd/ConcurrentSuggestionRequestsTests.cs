using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Courses entre requêtes simultanées sur les stratégies d'économies, avec les vrais cas d'utilisation et la vraie base de test :
// chaque requête a son propre accès à la base et sa propre transaction, comme dans l'API (SS §5).
[Collection(RealDatabaseCollection.Name)]
public class ConcurrentSuggestionRequestsTests
{
    private const int SimultaneousRequestCount = 20;

    // Enregistre pour de vrai un compte confirmé avec ses catégories, et les opérations qui donnent au mois évalué ses deux
    // stratégies (voir StrategyTestRows).
    private static async Task<User> SaveAccountWithDataAsync(string email, DateOnly month)
    {
        var account = new User { Email = email, PasswordHash = "empreinte-de-test", IsEmailConfirmed = true };
        await using (var databaseContext = LocalTestDatabase.CreateDatabaseContext())
        {
            databaseContext.Add(account);
            databaseContext.Categories.AddRange(DefaultCategories.CreateForUser(account.Id));
            await databaseContext.SaveChangesAsync();
        }

        await StrategyTestRows.SaveMonthWithStrategiesAsync(account.Id, month);

        return account;
    }

    // Le mois évalué le jour où le test tourne.
    private static DateOnly EvaluatedMonth()
    {
        return SuggestionRules.FindEvaluatedMonth(UsersCalendar.FindToday(DateTimeOffset.UtcNow));
    }

    // Lit en base les stratégies du compte et le budget de sa catégorie « Alimentation ».
    private static async Task<(List<SavingsSuggestion> Suggestions, int? FoodBudget)> ReadSavedAsync(Guid userId)
    {
        await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
        var suggestions = await databaseContext.SavingsSuggestions.AsNoTracking().Where(row => row.UserId == userId).ToListAsync();
        var food = await databaseContext.Categories.AsNoTracking().SingleAsync(row => row.UserId == userId && row.Name == "Alimentation");

        return (suggestions, food.MonthlyBudgetInCents);
    }

    // Calcule le mois de ce compte, puis donne son dépassement d'« Alimentation ».
    private static async Task<SavingsSuggestion> CalculateThenFindOverrunAsync(ApiFactoryWithRealDatabase api, Guid userId)
    {
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await CalculateThenListAsync(scope.ServiceProvider, userId);
        }

        return (await ReadSavedAsync(userId)).Suggestions.Single(row => row.Rule == SuggestionRule.CategoryOverrun);
    }

    // Calcule le mois de ce compte comme la tâche horaire, puis lit ses stratégies, avec les vrais cas d'utilisation, dans la
    // portée de la requête. La tâche entière n'est pas lancée : elle toucherait les comptes des autres tests de la base.
    private static async Task<SuggestionList> CalculateThenListAsync(IServiceProvider services, Guid userId)
    {
        var calculation = services.GetRequiredService<SuggestionCalculationService>();
        await calculation.CalculateAsync(userId, calculation.FindEvaluatedMonth());

        return await services.GetRequiredService<SuggestionListService>().ListAsync(userId);
    }

    // GR Stratégies : 20 calculs du même mois en même temps, par exemple deux passages de la tâche, ne l'enregistrent qu'une
    // fois. Tous voient les deux mêmes stratégies, et la base n'en garde que deux. Sans le contrôle du verrou des stratégies,
    // chaque calcul enregistrerait le mois, et les index uniques refuseraient les doublons.
    [Fact]
    public async Task SimultaneousCalculationsSaveTheMonthOnce()
    {
        using var api = new ApiFactoryWithRealDatabase();
        var email = CreateUniqueEmail("course-suggestions-calcul");

        try
        {
            var account = await SaveAccountWithDataAsync(email, EvaluatedMonth());

            var results = await SimultaneousRequests.RunAsync(api, SimultaneousRequestCount, (services, _) => CalculateThenListAsync(services, account.Id));

            var (saved, _) = await ReadSavedAsync(account.Id);
            Assert.Equal(2, saved.Count);
            var savedIds = saved.Select(row => row.Id).OrderBy(id => id).ToList();
            Assert.All(results, result => Assert.Equal(savedIds, result.Suggestions.Select(view => view.Id).OrderBy(id => id).ToList()));
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // SS §5 : 20 clics simultanés sur « accepter » le même dépassement avec son budget ne donnent qu'une réponse. Les autres
    // trouvent la stratégie déjà acceptée, et le budget de la catégorie est celui proposé.
    [Fact]
    public async Task SimultaneousAcceptancesAnswerOnce()
    {
        using var api = new ApiFactoryWithRealDatabase();
        var email = CreateUniqueEmail("course-strategies-accepter");

        try
        {
            var account = await SaveAccountWithDataAsync(email, EvaluatedMonth());
            var overrun = await CalculateThenFindOverrunAsync(api, account.Id);

            var results = await SimultaneousRequests.RunAsync(api, SimultaneousRequestCount, (services, _) =>
                services.GetRequiredService<SuggestionAcceptanceService>().AcceptAsync(account.Id, overrun.Id, true));

            Assert.Equal(1, results.Count(result => result is SuggestionAcceptanceResult.Accepted));
            Assert.Equal(SimultaneousRequestCount - 1, results.Count(result => result is SuggestionAcceptanceResult.AlreadyAnswered));
            var (saved, foodBudget) = await ReadSavedAsync(account.Id);
            Assert.Equal(SuggestionStatus.Accepted, saved.Single(row => row.Id == overrun.Id).Status);
            Assert.Equal(StrategyTestRows.ProposedBudget, foodBudget);
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }

    // « Accepter avec le budget » et « ignorer » au même instant, 10 fois chacun : une seule réponse gagne. Si c'est
    // « accepter », la catégorie a le budget proposé ; si c'est « ignorer », elle n'en a aucun.
    [Fact]
    public async Task AcceptAndIgnoreAtTheSameMomentGiveOneAnswer()
    {
        using var api = new ApiFactoryWithRealDatabase();
        var email = CreateUniqueEmail("course-strategies-reponses");

        try
        {
            var account = await SaveAccountWithDataAsync(email, EvaluatedMonth());
            var overrun = await CalculateThenFindOverrunAsync(api, account.Id);

            var results = await SimultaneousRequests.RunAsync<object>(api, SimultaneousRequestCount, async (services, requestNumber) =>
                requestNumber % 2 == 0
                    ? await services.GetRequiredService<SuggestionAcceptanceService>().AcceptAsync(account.Id, overrun.Id, true)
                    : await services.GetRequiredService<SuggestionDismissalService>().DismissAsync(account.Id, overrun.Id));

            var winners = results.Count(result => result is SuggestionAcceptanceResult.Accepted or SuggestionDismissalResult.Dismissed);
            Assert.Equal(1, winners);
            Assert.Equal(SimultaneousRequestCount - 1, results.Count(result =>
                result is SuggestionAcceptanceResult.AlreadyAnswered or SuggestionDismissalResult.AlreadyAnswered));
            var (saved, foodBudget) = await ReadSavedAsync(account.Id);
            var answered = saved.Single(row => row.Id == overrun.Id);
            Assert.NotEqual(SuggestionStatus.Proposed, answered.Status);
            Assert.Equal(answered.Status == SuggestionStatus.Accepted ? (int?)StrategyTestRows.ProposedBudget : null, foodBudget);
        }
        finally
        {
            await DeleteAccountAsync(email);
        }
    }
}
