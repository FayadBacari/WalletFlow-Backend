using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using WalletFlow.Api.Controllers;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;
using static WalletFlow.Tests.Api.LoginRequestTestValues;
using static WalletFlow.Tests.Api.TwoFactorRequestTestValues;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Api;

// Vérifie les routes des stratégies d'économies (GR Stratégies, SS §4, §5, §6 et §11) dans la vraie API, avec une fausse base.
// Chaque test avance l'horloge du 4 au 5 novembre 2026 avant toute connexion : le mois évalué est octobre.
public class SuggestionEndpointTests
{
    private const string SuggestionsEndpoint = "/api/suggestions";
    private const string OtherUserEmail = "autre-utilisateur@exemple.test";
    private static readonly DateOnly October = new DateOnly(2026, 10, 1);

    // Un utilisateur connecté : son navigateur, son jeton anti-CSRF et son compte.
    private sealed record LoggedInUser(HttpClient Client, string CsrfToken, User Account);

    // Ajoute un compte avec ses catégories par défaut, le connecte dans un nouveau navigateur, et lui donne un compte bancaire
    // avec ce solde.
    private static async Task<LoggedInUser> LogInWithBalanceAsync(ApiFactoryWithFakes api, int balanceInCents, string email = Email)
    {
        api.Clock.Advance(TimeSpan.FromDays(1));
        var account = await AddAccountAsync(api, email);
        api.CategoryRepository.SavedCategories.AddRange(DefaultCategories.CreateForUser(account.Id));
        var client = CreateBrowserClient(api);
        var csrfToken = await LogInThenGetCsrfTokenAsync(client, email);
        var connection = new BankConnection
        {
            ExternalConnectionId = "session-" + Guid.NewGuid(),
            BankName = "Banque de test",
            AuthorizationExpiresAt = api.Clock.GetUtcNow().UtcDateTime.AddDays(100),
            UserId = account.Id
        };
        api.BankRepository.SavedConnections.Add(connection);
        api.BankRepository.SavedAccounts.Add(new BankAccount
        {
            ExternalAccountId = "compte-" + Guid.NewGuid(),
            Name = "Compte courant",
            BalanceInCents = balanceInCents,
            BalanceUpdatedAt = api.Clock.GetUtcNow().UtcDateTime,
            BankConnectionId = connection.Id
        });

        return new LoggedInUser(client, csrfToken, account);
    }

    // Garde directement une stratégie proposée de ce compte pour octobre, avec la référence de son mois évalué.
    private static SavingsSuggestion SaveSuggestion(
        ApiFactoryWithFakes api,
        User account,
        SuggestionRule rule,
        int savingsInCents,
        Guid? categoryId = null,
        long? referenceInCents = null)
    {
        var suggestion = new SavingsSuggestion
        {
            Rule = rule,
            Month = October,
            MonthlySavingsInCents = savingsInCents,
            ReferenceInCents = referenceInCents,
            UserId = account.Id,
            CategoryId = categoryId
        };
        api.SuggestionRepository.SavedSuggestions.Add(suggestion);

        return suggestion;
    }

    // Donne la catégorie de ce compte qui porte ce nom.
    private static Category CategoryOf(ApiFactoryWithFakes api, User account, string name)
    {
        return api.CategoryRepository.SavedCategories.Single(category => category.UserId == account.Id && category.Name == name);
    }

    // Garde un dépassement d'octobre dans « Alimentation » : 130 € dépensés, 30 € à économiser, et donc 100 € de budget proposé.
    private static SavingsSuggestion SaveFoodOverrun(ApiFactoryWithFakes api, User account)
    {
        return SaveSuggestion(api, account, SuggestionRule.CategoryOverrun, 3_000, CategoryOf(api, account, "Alimentation").Id, 13_000);
    }

    // Envoie cette requête, avec ce corps et ce jeton anti-CSRF si le test en donne.
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string address, object? body, string? csrfToken)
    {
        var request = new HttpRequestMessage(method, address);

        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (csrfToken != null)
        {
            request.Headers.Add(AntiforgeryConfiguration.CsrfHeaderName, csrfToken);
        }

        return await client.SendAsync(request);
    }

    // Accepte cette stratégie, en demandant ou non le budget proposé.
    private static async Task<HttpResponseMessage> AcceptAsync(LoggedInUser user, Guid suggestionId, bool setBudget)
    {
        return await SendAsync(user.Client, HttpMethod.Post, AcceptAddress(suggestionId), new { setBudget }, user.CsrfToken);
    }

    // Ignore cette stratégie.
    private static async Task<HttpResponseMessage> IgnoreAsync(LoggedInUser user, Guid suggestionId)
    {
        return await SendAsync(user.Client, HttpMethod.Post, IgnoreAddress(suggestionId), null, user.CsrfToken);
    }

    // Adresse de l'acceptation de cette stratégie.
    private static string AcceptAddress(Guid suggestionId)
    {
        return SuggestionsEndpoint + "/" + suggestionId + "/accept";
    }

    // Adresse de l'ignorance de cette stratégie.
    private static string IgnoreAddress(Guid suggestionId)
    {
        return SuggestionsEndpoint + "/" + suggestionId + "/ignore";
    }

    // Lit le corps JSON d'une réponse.
    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    // Lit le message d'erreur de ce champ dans une réponse refusée.
    private static async Task<string?> ReadFieldErrorAsync(HttpResponseMessage response, string field)
    {
        return (await ReadJsonAsync(response)).GetProperty("errors").GetProperty(field)[0].GetString();
    }

    // Compte les accès refusés notés au journal pour ce compte (SS §11).
    private static int CountAccessDenied(ApiFactoryWithFakes api, User account)
    {
        return api.SecurityEventRepository.SavedSecurityEvents.Count(securityEvent =>
            securityEvent.Type == SecurityEventType.AccessDenied
            && securityEvent.Result == SecurityEventResult.Failure
            && securityEvent.UserId == account.Id);
    }

    // --- Session et jeton anti-CSRF

    [Fact]
    public async Task EverySuggestionRouteNeedsASession()
    {
        using var api = new ApiFactoryWithFakes();
        var client = CreateBrowserClient(api);
        var anyId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(SuggestionsEndpoint)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Post, AcceptAddress(anyId), new { setBudget = true }, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Post, IgnoreAddress(anyId), null, null)).StatusCode);
    }

    // SS §6 : sans jeton anti-CSRF, une réponse à une stratégie est refusée, et rien ne change, ni le budget.
    [Fact]
    public async Task AnswersWithoutCsrfTokenChangeNothing()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 100_000);
        var suggestion = SaveFoodOverrun(api, user.Account);

        var acceptance = await SendAsync(user.Client, HttpMethod.Post, AcceptAddress(suggestion.Id), new { setBudget = true }, null);
        var dismissal = await SendAsync(user.Client, HttpMethod.Post, IgnoreAddress(suggestion.Id), null, null);

        Assert.Equal(HttpStatusCode.BadRequest, acceptance.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, dismissal.StatusCode);
        Assert.Equal(SuggestionStatus.Proposed, suggestion.Status);
        Assert.Null(CategoryOf(api, user.Account, "Alimentation").MonthlyBudgetInCents);
    }

    // --- Liste

    // SS §6 : la lecture ne calcule rien. La tâche horaire calcule octobre : 2 000 € de revenus pour 1 700 € de dépenses. La
    // lecture suivante donne le mois, la règle en clair, le montant par mois, l'absence de budget proposé, et les économies
    // déjà réalisées. Ce sont des données financières : la réponse interdit toute copie en cache.
    [Fact]
    public async Task ReadingNeverCalculatesAndTheHourlyTaskDoes()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 100_000);
        var housing = api.CategoryRepository.SavedCategories.Single(category => category.UserId == user.Account.Id && category.Name == "Logement");
        var income = api.CategoryRepository.SavedCategories.Single(category => category.UserId == user.Account.Id && category.Name == "Revenus");
        var bankAccount = api.BankRepository.SavedAccounts.Single();
        api.TransactionRepository.SavedTransactions.Add(new BankTransaction
        {
            ExternalTransactionId = "salaire",
            TransactionDate = October,
            Label = "SALAIRE",
            AmountInCents = 200_000,
            BankAccountId = bankAccount.Id,
            CategoryId = income.Id
        });
        api.TransactionRepository.SavedTransactions.Add(new BankTransaction
        {
            ExternalTransactionId = "loyer",
            TransactionDate = October.AddDays(4),
            Label = "LOYER",
            AmountInCents = -170_000,
            BankAccountId = bankAccount.Id,
            CategoryId = housing.Id
        });

        var beforePass = await ReadJsonAsync(await user.Client.GetAsync(SuggestionsEndpoint));
        Assert.Empty(beforePass.GetProperty("suggestions").EnumerateArray());
        Assert.Empty(api.SuggestionRepository.SavedSuggestions);
        Assert.Null(user.Account.LastSuggestionMonth);
        await new SuggestionsBackgroundService(
            api.Services.GetRequiredService<IServiceScopeFactory>(),
            new FakeBackgroundTaskLocks(),
            api.Clock,
            new BackgroundTaskHealth(),
            NullLogger<SuggestionsBackgroundService>.Instance).RunPassAsync();

        var response = await user.Client.GetAsync(SuggestionsEndpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await ReadJsonAsync(response);
        Assert.Equal("2026-10-01", body.GetProperty("month").GetString());
        Assert.Equal(0, body.GetProperty("savedInCents").GetInt64());
        var only = Assert.Single(body.GetProperty("suggestions").EnumerateArray());
        Assert.Equal("insufficientSavings", only.GetProperty("rule").GetString());
        Assert.Equal(10_000, only.GetProperty("monthlySavingsInCents").GetInt32());
        Assert.Equal(JsonValueKind.Null, only.GetProperty("categoryId").ValueKind);
        Assert.Equal(JsonValueKind.Null, only.GetProperty("proposedBudgetInCents").ValueKind);
        Assert.Equal(October, user.Account.LastSuggestionMonth);
    }

    // La règle « dépassement » donne sa catégorie, son nom et son budget proposé ; une stratégie d'un autre n'apparaît
    // jamais, ni ses économies (SS §4).
    [Fact]
    public async Task ListGivesTheCategoryOfAnOverrunAndOnlyOwnSuggestions()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 0);
        var other = await AddAccountAsync(api, OtherUserEmail);
        user.Account.NoteSuggestionMonth(October);
        var overrun = SaveFoodOverrun(api, user.Account);
        var ofOther = SaveSuggestion(api, other, SuggestionRule.InsufficientSavings, 9_000, referenceInCents: 1_000);
        ofOther.Accept(api.Clock.GetUtcNow().UtcDateTime);
        api.SuggestionRepository.SavedRealizedSavings.Add(new RealizedSaving { SuggestionId = ofOther.Id, Month = October.AddMonths(1), AmountInCents = 9_000 });

        var body = await ReadJsonAsync(await user.Client.GetAsync(SuggestionsEndpoint));

        var only = Assert.Single(body.GetProperty("suggestions").EnumerateArray());
        Assert.Equal(overrun.Id, only.GetProperty("id").GetGuid());
        Assert.Equal("categoryOverrun", only.GetProperty("rule").GetString());
        Assert.Equal(overrun.CategoryId, only.GetProperty("categoryId").GetGuid());
        Assert.Equal("Alimentation", only.GetProperty("categoryName").GetString());
        Assert.Equal("2026-10-01", only.GetProperty("month").GetString());
        Assert.Equal(10_000, only.GetProperty("proposedBudgetInCents").GetInt32());
        Assert.Equal(0, body.GetProperty("savedInCents").GetInt64());
    }

    // --- Accepter

    // Accepter sans le budget répond 200, sans nouveau budget : la catégorie garde le sien. Les économies que la stratégie
    // réalise ensuite s'ajoutent à la liste.
    [Fact]
    public async Task AcceptingWithoutBudgetOnlyAnswers()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 100_000);
        user.Account.NoteSuggestionMonth(October);
        var suggestion = SaveFoodOverrun(api, user.Account);

        var response = await AcceptAsync(user, suggestion.Id, false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await ReadJsonAsync(response)).GetProperty("newBudgetInCents").ValueKind);
        Assert.Equal(SuggestionStatus.Accepted, suggestion.Status);
        Assert.Null(CategoryOf(api, user.Account, "Alimentation").MonthlyBudgetInCents);
        api.SuggestionRepository.SavedRealizedSavings.Add(new RealizedSaving { SuggestionId = suggestion.Id, Month = October.AddMonths(1), AmountInCents = 2_500 });
        Assert.Equal(2_500, (await ReadJsonAsync(await user.Client.GetAsync(SuggestionsEndpoint))).GetProperty("savedInCents").GetInt64());
    }

    // GR Stratégies : accepter avec le budget fixe celui de la catégorie à sa moyenne des 3 mois, et la réponse le donne.
    [Fact]
    public async Task AcceptingWithBudgetSetsTheProposedBudget()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 100_000);
        var suggestion = SaveFoodOverrun(api, user.Account);

        var response = await AcceptAsync(user, suggestion.Id, true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(10_000, (await ReadJsonAsync(response)).GetProperty("newBudgetInCents").GetInt32());
        Assert.Equal(10_000, CategoryOf(api, user.Account, "Alimentation").MonthlyBudgetInCents);
        Assert.Equal(SuggestionStatus.Accepted, suggestion.Status);
    }

    // Les refus : le budget demandé à une stratégie qui n'en propose aucun, un champ manquant ou d'un autre type, et une
    // stratégie déjà répondue. Aucun ne change de budget par erreur.
    [Fact]
    public async Task AcceptanceRefusalsExplainWhy()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 20_000);
        var suggestion = SaveSuggestion(api, user.Account, SuggestionRule.InsufficientSavings, 30_000, referenceInCents: 1_000);

        var withoutBudget = await AcceptAsync(user, suggestion.Id, true);
        var missingField = await SendAsync(user.Client, HttpMethod.Post, AcceptAddress(suggestion.Id), new { }, user.CsrfToken);
        var wrongType = await SendAsync(user.Client, HttpMethod.Post, AcceptAddress(suggestion.Id), new { setBudget = "oui" }, user.CsrfToken);
        var noBody = await SendAsync(user.Client, HttpMethod.Post, AcceptAddress(suggestion.Id), null, user.CsrfToken);

        Assert.Equal(HttpStatusCode.BadRequest, withoutBudget.StatusCode);
        Assert.Equal(ErrorMessages.StrategyWithoutBudget, await ReadFieldErrorAsync(withoutBudget, "setBudget"));
        Assert.Equal(HttpStatusCode.BadRequest, missingField.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, noBody.StatusCode);
        Assert.Equal(SuggestionStatus.Proposed, suggestion.Status);

        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(user, suggestion.Id, false)).StatusCode);
        await AssertProblemTitleAsync(await AcceptAsync(user, suggestion.Id, false), HttpStatusCode.Conflict, ErrorMessages.SuggestionAlreadyAnswered);
        await AssertProblemTitleAsync(await IgnoreAsync(user, suggestion.Id), HttpStatusCode.Conflict, ErrorMessages.SuggestionAlreadyAnswered);
        Assert.All(api.CategoryRepository.SavedCategories, category => Assert.Null(category.MonthlyBudgetInCents));
    }

    // --- Ignorer

    [Fact]
    public async Task IgnoringAnswersWithoutContent()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 0);
        var suggestion = SaveSuggestion(api, user.Account, SuggestionRule.InsufficientSavings, 5_000);

        var response = await IgnoreAsync(user, suggestion.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(SuggestionStatus.Ignored, suggestion.Status);
        Assert.Equal(api.Clock.GetUtcNow().UtcDateTime, suggestion.StatusChangedAt);
    }

    // --- Contrôle d'accès (SS §4 et §11)

    // La stratégie d'un autre répond 404, comme un identifiant inconnu, et l'essai est noté au journal. Son budget ne
    // change jamais. Un identifiant inconnu n'est pas noté : personne ne possède la ressource.
    [Fact]
    public async Task ResourcesOfAnotherAreNotFoundAndJournaled()
    {
        using var api = new ApiFactoryWithFakes();
        var user = await LogInWithBalanceAsync(api, 100_000);
        var other = await AddAccountAsync(api, OtherUserEmail);
        api.CategoryRepository.SavedCategories.AddRange(DefaultCategories.CreateForUser(other.Id));
        var suggestionOfOther = SaveFoodOverrun(api, other);

        var acceptOther = await AcceptAsync(user, suggestionOfOther.Id, true);
        var ignoreOther = await IgnoreAsync(user, suggestionOfOther.Id);
        var unknown = await IgnoreAsync(user, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, acceptOther.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ignoreOther.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(2, CountAccessDenied(api, user.Account));
        Assert.Equal(SuggestionStatus.Proposed, suggestionOfOther.Status);
        Assert.Null(CategoryOf(api, other, "Alimentation").MonthlyBudgetInCents);
    }

    // --- Limites

    // Chaque réponse à une stratégie limite la taille de sa requête, et une acceptation tient largement dans cette limite.
    [Fact]
    public void AnswerRoutesLimitTheirRequestSize()
    {
        foreach (var methodName in new[] { nameof(SuggestionsController.Accept), nameof(SuggestionsController.Ignore) })
        {
            var limit = typeof(SuggestionsController).GetMethod(methodName)!.GetCustomAttribute<RequestSizeLimitAttribute>();
            Assert.NotNull(limit);
        }

        var json = "{\"setBudget\":false}";
        Assert.True(Encoding.UTF8.GetByteCount(json) * 6 <= RequestSizeConfiguration.MaximumSuggestionRequestBytes);
    }
}
