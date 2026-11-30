using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Configuration;
using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.Api.TwoFactorRequestTestValues;
using static WalletFlow.Tests.EndToEnd.RealAccountSteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Parcourt les stratégies d'économies comme deux utilisateurs, sur la vraie API et la vraie base de test (GR Stratégies,
// SS §4, §5 et §11) : le calcul en SQL, le verrou des stratégies, les index uniques et le journal sont les vrais.
// L'horloge est celle de la machine : le mois évalué est le dernier mois complet du jour où le test tourne.
[Collection(RealDatabaseCollection.Name)]
public class SuggestionJourneyTests
{
    private const string SuggestionsEndpoint = "/api/suggestions";

    // Envoie cette requête avec le jeton anti-CSRF.
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string address, object? body, string csrfToken)
    {
        var request = new HttpRequestMessage(method, address);

        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add(AntiforgeryConfiguration.CsrfHeaderName, csrfToken);

        return await client.SendAsync(request);
    }

    // Lit la liste des stratégies avec ce client.
    private static async Task<JsonElement> ListAsync(HttpClient client)
    {
        var response = await client.GetAsync(SuggestionsEndpoint);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    // Calcule le mois de ce compte comme la tâche horaire. La tâche entière n'est pas lancée : elle toucherait les comptes des
    // autres tests de la base.
    private static async Task CalculateMonthAsync(ApiFactoryWithRealDatabase api, Guid userId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var calculation = scope.ServiceProvider.GetRequiredService<SuggestionCalculationService>();
        await calculation.CalculateAsync(userId, calculation.FindEvaluatedMonth());
    }

    // Donne l'identifiant de la stratégie de cette règle dans une liste lue.
    private static Guid IdOf(JsonElement list, string rule)
    {
        return list.GetProperty("suggestions").EnumerateArray()
            .Single(suggestion => suggestion.GetProperty("rule").GetString() == rule)
            .GetProperty("id").GetGuid();
    }

    // A voit ses deux stratégies, accepte le dépassement avec son budget proposé, ignore l'autre, et voit le budget de sa
    // catégorie changé. B ne voit rien de A et ne peut répondre à aucune de ses stratégies : 404, noté au journal au nom de B.
    [Fact]
    public async Task SuggestionsLiveTheirWholeLifeThroughTheRealApi()
    {
        using var api = new ApiFactoryWithRealDatabase();
        var emailA = CreateUniqueEmail("parcours-suggestions-a");
        var emailB = CreateUniqueEmail("parcours-suggestions-b");
        var browserA = CreateBrowser(api);
        var browserB = CreateBrowser(api);
        var month = SuggestionRules.FindEvaluatedMonth(UsersCalendar.FindToday(DateTimeOffset.UtcNow));

        try
        {
            await RegisterThenConfirmAsync(api, browserA, emailA);
            await RegisterThenConfirmAsync(api, browserB, emailB);
            var csrfTokenA = await LogInThenGetCsrfTokenAsync(browserA, emailA);
            var csrfTokenB = await LogInThenGetCsrfTokenAsync(browserB, emailB);
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var accountA = await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Email == emailA);
            var accountB = await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Email == emailB);
            await StrategyTestRows.SaveMonthWithStrategiesAsync(accountA.Id, month);

            var beforeCalculation = await ListAsync(browserA);
            await CalculateMonthAsync(api, accountA.Id);
            await CalculateMonthAsync(api, accountB.Id);
            var listOfA = await ListAsync(browserA);
            var listOfB = await ListAsync(browserB);

            Assert.Equal(0, beforeCalculation.GetProperty("suggestions").GetArrayLength());

            Assert.Equal(month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), listOfA.GetProperty("month").GetString());
            Assert.Equal(2, listOfA.GetProperty("suggestions").GetArrayLength());
            Assert.Equal(0, listOfB.GetProperty("suggestions").GetArrayLength());
            var overrun = IdOf(listOfA, "categoryOverrun");
            var insufficient = IdOf(listOfA, "insufficientSavings");
            var overrunView = listOfA.GetProperty("suggestions").EnumerateArray().Single(view => view.GetProperty("id").GetGuid() == overrun);
            Assert.Equal(StrategyTestRows.OverrunSavings, overrunView.GetProperty("monthlySavingsInCents").GetInt32());
            Assert.Equal(StrategyTestRows.ProposedBudget, overrunView.GetProperty("proposedBudgetInCents").GetInt32());

            var acceptByB = await SendAsync(browserB, HttpMethod.Post, SuggestionsEndpoint + "/" + overrun + "/accept", new { setBudget = true }, csrfTokenB);
            var ignoreByB = await SendAsync(browserB, HttpMethod.Post, SuggestionsEndpoint + "/" + insufficient + "/ignore", null, csrfTokenB);
            Assert.Equal(HttpStatusCode.NotFound, acceptByB.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, ignoreByB.StatusCode);

            var acceptByA = await SendAsync(browserA, HttpMethod.Post, SuggestionsEndpoint + "/" + overrun + "/accept", new { setBudget = true }, csrfTokenA);
            var ignoreByA = await SendAsync(browserA, HttpMethod.Post, SuggestionsEndpoint + "/" + insufficient + "/ignore", null, csrfTokenA);
            Assert.Equal(HttpStatusCode.OK, acceptByA.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, ignoreByA.StatusCode);
            var acceptance = JsonDocument.Parse(await acceptByA.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(StrategyTestRows.ProposedBudget, acceptance.GetProperty("newBudgetInCents").GetInt32());

            var after = await ListAsync(browserA);
            Assert.Equal(0, after.GetProperty("suggestions").GetArrayLength());
            Assert.Equal(0, after.GetProperty("savedInCents").GetInt64());
            var saved = await databaseContext.SavingsSuggestions.AsNoTracking().Where(row => row.UserId == accountA.Id).ToListAsync();
            Assert.Equal(2, saved.Count);
            Assert.Equal(SuggestionStatus.Accepted, saved.Single(row => row.Id == overrun).Status);
            Assert.Equal(SuggestionStatus.Ignored, saved.Single(row => row.Id == insufficient).Status);
            Assert.Equal(month, (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Id == accountA.Id)).LastSuggestionMonth);
            var foodOfA = await databaseContext.Categories.AsNoTracking().SingleAsync(row => row.UserId == accountA.Id && row.Name == "Alimentation");
            Assert.Equal(StrategyTestRows.ProposedBudget, foodOfA.MonthlyBudgetInCents);

            // SS §11 : deux essais de B sur les stratégies de A, notés au nom de B.
            var deniedAccesses = await databaseContext.SecurityEvents.AsNoTracking()
                .Where(row => row.Type == SecurityEventType.AccessDenied)
                .Where(row => row.UserId == accountA.Id || row.UserId == accountB.Id)
                .ToListAsync();
            Assert.Equal(2, deniedAccesses.Count);
            Assert.All(deniedAccesses, row => Assert.Equal(accountB.Id, row.UserId));
        }
        finally
        {
            await DeleteAccountAsync(emailA);
            await DeleteAccountAsync(emailB);
        }
    }
}
