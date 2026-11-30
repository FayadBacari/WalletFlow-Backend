using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Persistence.Repositories;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Infrastructure.BankTestRows;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie les stratégies d'économies et leurs économies réalisées dans la vraie base PostgreSQL locale, avec l'utilisateur de
// l'API (GR Stratégies, SS §4 et §5, DD §7 et §8, MPD).
// Chaque test travaille dans une transaction annulée à la fin : la base reste vide.
public class SuggestionRepositoryTests
{
    private static readonly DateOnly October = new DateOnly(2026, 10, 1);

    // Enregistre ces stratégies, puis oublie les objets gardés en mémoire.
    private static async Task SaveSuggestionsAsync(WalletFlowDatabaseContext databaseContext, params SavingsSuggestion[] suggestions)
    {
        databaseContext.SavingsSuggestions.AddRange(suggestions);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();
    }

    // Crée une stratégie proposée de cet utilisateur pour octobre, de 50 € par mois sur une référence de 200 €, sans
    // l'enregistrer.
    private static SavingsSuggestion CreateSuggestion(
        Guid userId,
        SuggestionRule rule = SuggestionRule.InsufficientSavings,
        Guid? categoryId = null,
        SuggestionStatus status = SuggestionStatus.Proposed)
    {
        return new SavingsSuggestion
        {
            Rule = rule,
            Month = October,
            MonthlySavingsInCents = 5_000,
            ReferenceInCents = 20_000,
            Status = status,
            StatusChangedAt = status == SuggestionStatus.Proposed ? null : Now,
            UserId = userId,
            CategoryId = categoryId
        };
    }

    // Lit la catégorie de ce compte qui porte ce nom.
    private static async Task<Category> ReadCategoryAsync(WalletFlowDatabaseContext databaseContext, Guid userId, string name)
    {
        return await databaseContext.Categories.AsNoTracking().SingleAsync(category => category.UserId == userId && category.Name == name);
    }

    // DD §8 : une stratégie ignorée est effacée à la fin de sa pause de 30 jours, même sans calcul. Une stratégie encore en
    // pause, proposée ou acceptée reste.
    [Fact]
    public async Task IgnoredSuggestionsAreDeletedOnceTheirPauseEnded()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await BankTestRows.SaveAccountAsync(databaseContext, "test-suggestions-pause@exemple.test");
        var categoryIds = await databaseContext.Categories.AsNoTracking()
            .Where(category => category.UserId == account.Id)
            .OrderBy(category => category.Name)
            .Select(category => category.Id)
            .Take(2)
            .ToListAsync();
        var ended = CreateSuggestion(account.Id, status: SuggestionStatus.Ignored);
        var stillPaused = new SavingsSuggestion
        {
            Rule = SuggestionRule.CategoryOverrun,
            Month = October,
            MonthlySavingsInCents = 5_000,
            ReferenceInCents = 20_000,
            Status = SuggestionStatus.Ignored,
            StatusChangedAt = Now.AddSeconds(1),
            UserId = account.Id,
            CategoryId = categoryIds[0]
        };
        var accepted = CreateSuggestion(account.Id, SuggestionRule.CategoryOverrun, categoryIds[1], SuggestionStatus.Accepted);
        await SaveSuggestionsAsync(databaseContext, ended, stillPaused, accepted);

        var deletedCount = await new SuggestionRepository(databaseContext).DeleteIgnoredBeforeAsync(Now);

        Assert.True(deletedCount >= 1);
        var kept = await databaseContext.SavingsSuggestions.AsNoTracking()
            .Where(row => row.UserId == account.Id)
            .Select(row => row.Id)
            .ToListAsync();
        Assert.Equal(new[] { stillPaused.Id, accepted.Id }.Order(), kept.Order());
    }

    // SS §4 : chaque recherche ne voit que les stratégies de l'utilisateur, même avec l'identifiant de celle d'un autre.
    [Fact]
    public async Task SearchesSeeOnlyTheSuggestionsOfTheUser()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = await SaveConfirmedAccountAsync(databaseContext, "test-suggestions-acces@exemple.test");
        var otherUser = await SaveConfirmedAccountAsync(databaseContext, "test-suggestions-acces-autre@exemple.test");
        var own = CreateSuggestion(user.Id);
        var ofOther = CreateSuggestion(otherUser.Id);
        await SaveSuggestionsAsync(databaseContext, own, ofOther);
        var repository = new SuggestionRepository(databaseContext);

        Assert.Null(await repository.FindAsync(user.Id, ofOther.Id));
        Assert.Equal(own.Id, (await repository.FindAsync(user.Id, own.Id))?.Id);
        Assert.Equal(new List<Guid> { own.Id }, (await repository.FindAllAsync(user.Id)).Select(suggestion => suggestion.Id).ToList());
    }

    // DD §11 : les économies réalisées additionnent celles des stratégies de l'utilisateur, jamais celles d'un autre. Celles
    // d'un dépassement dont la catégorie est supprimée restent comptées : la stratégie reste, sans catégorie (ON DELETE SET
    // NULL). Les lire ne les suit pas.
    [Fact]
    public async Task SavedMoneyCountsOnlyTheUsersRealizedSavings()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = await SaveAccountAsync(databaseContext, "test-strategies-economies@exemple.test");
        var otherUser = await SaveConfirmedAccountAsync(databaseContext, "test-strategies-economies-autre@exemple.test");
        var leisure = await ReadCategoryAsync(databaseContext, user.Id, "Loisirs");
        var accepted = CreateSuggestion(user.Id, status: SuggestionStatus.Accepted);
        var overrun = CreateSuggestion(user.Id, SuggestionRule.CategoryOverrun, leisure.Id, SuggestionStatus.Accepted);
        var acceptedOfOther = CreateSuggestion(otherUser.Id, status: SuggestionStatus.Accepted);
        await SaveSuggestionsAsync(databaseContext, accepted, overrun, acceptedOfOther);
        databaseContext.RealizedSavings.AddRange(
            new RealizedSaving { SuggestionId = accepted.Id, Month = October.AddMonths(1), AmountInCents = 2_500 },
            new RealizedSaving { SuggestionId = accepted.Id, Month = October.AddMonths(2), AmountInCents = 1_000 },
            new RealizedSaving { SuggestionId = overrun.Id, Month = October.AddMonths(1), AmountInCents = 700 },
            new RealizedSaving { SuggestionId = acceptedOfOther.Id, Month = October.AddMonths(1), AmountInCents = 9_000 });
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();
        var repository = new SuggestionRepository(databaseContext);

        Assert.Equal(4_200, await repository.SumSavedAsync(user.Id));
        Assert.Equal(3, (await repository.FindRealizedSavingsAsync(user.Id)).Count);
        Assert.Empty(databaseContext.ChangeTracker.Entries());

        await databaseContext.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM categorie WHERE id_categorie = {leisure.Id}");

        Assert.Null((await databaseContext.SavingsSuggestions.AsNoTracking().SingleAsync(row => row.Id == overrun.Id)).CategoryId);
        Assert.Equal(4_200, await repository.SumSavedAsync(user.Id));
        Assert.Equal(0, await repository.SumSavedAsync(Guid.NewGuid()));
    }

    // Une stratégie effacée emporte ses économies (ON DELETE CASCADE) : PrepareDeletion n'en laisse aucune derrière elle.
    [Fact]
    public async Task DeletedStrategyTakesItsRealizedSavings()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = await SaveConfirmedAccountAsync(databaseContext, "test-strategies-effacement@exemple.test");
        var accepted = CreateSuggestion(user.Id, status: SuggestionStatus.Accepted);
        await SaveSuggestionsAsync(databaseContext, accepted);
        databaseContext.RealizedSavings.Add(new RealizedSaving { SuggestionId = accepted.Id, Month = October.AddMonths(1), AmountInCents = 2_500 });
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();
        var repository = new SuggestionRepository(databaseContext);

        repository.PrepareDeletion(Assert.Single(await repository.FindAllAsync(user.Id)));

        Assert.True(await TrySaveChangesAsync(databaseContext));
        Assert.False(await databaseContext.RealizedSavings.AnyAsync(row => row.SuggestionId == accepted.Id));
    }

    // Une autre requête a mesuré le même mois juste avant : la clé primaire refuse, et c'est un conflit. Une stratégie effacée
    // entre-temps fait refuser la clé étrangère : un conflit aussi. Rien n'est gardé en double.
    [Fact]
    public async Task MeasureSavedOrStrategyDeletedMeanwhileIsAConflict()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = await SaveConfirmedAccountAsync(databaseContext, "test-strategies-mesure@exemple.test");
        var measured = CreateSuggestion(user.Id, status: SuggestionStatus.Accepted);
        var deleted = new SavingsSuggestion
        {
            Rule = SuggestionRule.InsufficientSavings,
            Month = October.AddMonths(-1),
            MonthlySavingsInCents = 5_000,
            ReferenceInCents = 20_000,
            Status = SuggestionStatus.Accepted,
            StatusChangedAt = Now,
            UserId = user.Id
        };
        await SaveSuggestionsAsync(databaseContext, measured, deleted);
        var november = October.AddMonths(1);
        var repository = new SuggestionRepository(databaseContext);
        repository.PrepareRealizedSaving(new RealizedSaving(measured, november, 1_000));

        await WriteAsAnotherRequestAsync(databaseContext, async () =>
            await databaseContext.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO economie_realisee (id_suggestion, mois_economie, montant_economie) VALUES ({measured.Id}, {november}, 2000)"));

        Assert.False(await TrySaveChangesAsync(databaseContext));
        Assert.Equal(2_000, (await databaseContext.RealizedSavings.AsNoTracking().SingleAsync(row => row.SuggestionId == measured.Id)).AmountInCents);

        repository.PrepareRealizedSaving(new RealizedSaving(deleted, november, 1_000));
        await WriteAsAnotherRequestAsync(databaseContext, async () =>
            await databaseContext.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM suggestion WHERE id_suggestion = {deleted.Id}"));

        Assert.False(await TrySaveChangesAsync(databaseContext));
        Assert.False(await databaseContext.RealizedSavings.AnyAsync(row => row.SuggestionId == deleted.Id));
    }

    // L'application ne peut pas écrire le repère à l'inscription (droits de walletflow_app) : EF Core ne l'envoie pas,
    // l'inscription passe, et le repère reste vide. Ensuite, l'application peut le noter.
    [Fact]
    public async Task SuggestionMonthIsNeverInsertedButCanBeNoted()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = new User
        {
            Email = "test-suggestions-repere@exemple.test",
            PasswordHash = "empreinte-de-test",
            LastSuggestionMonth = October
        };
        databaseContext.Users.Add(user);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();

        var saved = await databaseContext.Users.SingleAsync(row => row.Id == user.Id);
        Assert.Null(saved.LastSuggestionMonth);

        saved.NoteSuggestionMonth(October);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();

        Assert.Equal(October, (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Id == user.Id)).LastSuggestionMonth);
    }

    // Une autre lecture a enregistré la même stratégie du même mois juste avant : l'index unique refuse, et c'est un conflit,
    // pas une panne. Rien n'est gardé en double, pour une règle sans catégorie comme pour une catégorie dépassée.
    [Theory]
    [InlineData(SuggestionRule.InsufficientSavings)]
    [InlineData(SuggestionRule.CategoryOverrun)]
    public async Task SameSuggestionSavedMeanwhileIsAConflict(SuggestionRule rule)
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = await SaveAccountAsync(databaseContext, "test-suggestions-doublon@exemple.test");
        Guid? categoryId = rule == SuggestionRule.CategoryOverrun ? (await ReadCategoryAsync(databaseContext, user.Id, "Loisirs")).Id : null;
        var ruleCode = rule == SuggestionRule.CategoryOverrun ? "depassement_categorie" : "epargne_insuffisante";
        new SuggestionRepository(databaseContext).PrepareSuggestion(CreateSuggestion(user.Id, rule, categoryId));

        await WriteAsAnotherRequestAsync(databaseContext, async () =>
            await databaseContext.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO suggestion (regle_suggestion, mois_suggestion, economie_mensuelle, id_utilisateur, id_categorie) VALUES ({ruleCode}, {October}, 4000, {user.Id}, {categoryId})"));

        Assert.False(await TrySaveChangesAsync(databaseContext));
        Assert.Equal(1, await databaseContext.SavingsSuggestions.CountAsync(row => row.UserId == user.Id));
    }

    // La catégorie dépassée a été supprimée juste avant l'enregistrement : la clé étrangère refuse, et c'est un conflit.
    // Le passage suivant relit les opérations, qui sont passées dans « Autres ».
    [Fact]
    public async Task CategoryDeletedMeanwhileIsAConflict()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = await SaveAccountAsync(databaseContext, "test-suggestions-categorie@exemple.test");
        var leisure = await ReadCategoryAsync(databaseContext, user.Id, "Loisirs");
        new SuggestionRepository(databaseContext).PrepareSuggestion(CreateSuggestion(user.Id, SuggestionRule.CategoryOverrun, leisure.Id));

        await WriteAsAnotherRequestAsync(databaseContext, async () =>
            await databaseContext.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM categorie WHERE id_categorie = {leisure.Id}"));

        Assert.False(await TrySaveChangesAsync(databaseContext));
        Assert.False(await databaseContext.SavingsSuggestions.AnyAsync(row => row.UserId == user.Id));
    }

    // Chaîne réelle, du 5 novembre au 5 décembre 2026 : calcul, acceptation avec le budget, ignorance, puis mesure du mois
    // suivant, avec les vrais dépôts, la vraie unité de travail et la vraie base. Alimentation dépense 100 € par mois puis
    // 150 € en octobre ; octobre reçoit 2 000 € pour 1 750 € de dépenses. Novembre dépense 120 € en Alimentation.
    [Fact]
    public async Task StrategiesLiveTheirWholeLifeOnTheRealDatabase()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var user = await SaveAccountAsync(databaseContext, "test-strategies-chaine@exemple.test");
        var (_, account) = await SaveConnectionAsync(databaseContext, user.Id, "compte-strategies");
        var food = await ReadCategoryAsync(databaseContext, user.Id, "Alimentation");
        var housing = await ReadCategoryAsync(databaseContext, user.Id, "Logement");
        var income = await ReadCategoryAsync(databaseContext, user.Id, "Revenus");
        await SaveTransactionsAsync(
            databaseContext,
            CreateTransaction(account.Id, food.Id, "juillet", amountInCents: -10_000, date: new DateOnly(2026, 7, 1)),
            CreateTransaction(account.Id, food.Id, "aout", amountInCents: -10_000, date: new DateOnly(2026, 8, 3)),
            CreateTransaction(account.Id, food.Id, "septembre", amountInCents: -10_000, date: new DateOnly(2026, 9, 3)),
            CreateTransaction(account.Id, food.Id, "octobre", amountInCents: -15_000, date: new DateOnly(2026, 10, 3)),
            CreateTransaction(account.Id, housing.Id, "loyer", amountInCents: -160_000, date: new DateOnly(2026, 10, 5)),
            CreateTransaction(account.Id, income.Id, "salaire", amountInCents: 200_000, date: new DateOnly(2026, 10, 1)));
        var clock = new FakeTimeProvider();
        clock.Advance(TimeSpan.FromDays(1));
        var suggestionRepository = new SuggestionRepository(databaseContext);
        var calculation = new SuggestionCalculationService(
            suggestionRepository, new TransactionRepository(databaseContext), CreateAlertPreparation(databaseContext), CreateSavingService(databaseContext), clock);
        var list = new SuggestionListService(calculation, suggestionRepository, new CategoryRepository(databaseContext));
        var acceptance = new SuggestionAcceptanceService(
            suggestionRepository, new CategoryRepository(databaseContext), CreateBudgetAlerts(databaseContext, clock), CreateSavingService(databaseContext), clock);
        var dismissal = new SuggestionDismissalService(suggestionRepository, CreateSavingService(databaseContext), clock);

        var beforeCalculation = await list.ListAsync(user.Id);
        await calculation.CalculateAsync(user.Id, October);
        var first = await list.ListAsync(user.Id);
        var second = await list.ListAsync(user.Id);

        Assert.Empty(beforeCalculation.Suggestions);
        Assert.Equal(2, first.Suggestions.Count);
        Assert.Equal(first.Suggestions, second.Suggestions);
        Assert.Equal(October, (await databaseContext.Users.AsNoTracking().SingleAsync(row => row.Id == user.Id)).LastSuggestionMonth);
        Assert.Equal(new List<int> { 15_000, 5_000 }, first.Suggestions.Select(view => view.MonthlySavingsInCents).ToList());
        var overrun = first.Suggestions.Single(view => view.Rule == SuggestionRule.CategoryOverrun);
        var savings = first.Suggestions.Single(view => view.Rule == SuggestionRule.InsufficientSavings);
        Assert.Equal(("Alimentation", (int?)10_000), (overrun.CategoryName, overrun.ProposedBudgetInCents));
        Assert.Null(savings.ProposedBudgetInCents);
        var monthAlert = await databaseContext.Alerts.AsNoTracking().SingleAsync(row => row.UserId == user.Id);
        Assert.Equal((AlertKind.NewSuggestion, (DateOnly?)October), (monthAlert.Kind, monthAlert.Month));
        Assert.Equal(monthAlert.Id, (await databaseContext.EmailRequests.AsNoTracking().SingleAsync(row => row.UserId == user.Id)).AlertId);

        var accepted = Assert.IsType<SuggestionAcceptanceResult.Accepted>(await acceptance.AcceptAsync(user.Id, overrun.Id, true));
        Assert.IsType<SuggestionDismissalResult.Dismissed>(await dismissal.DismissAsync(user.Id, savings.Id));
        Assert.IsType<SuggestionAcceptanceResult.AlreadyAnswered>(await acceptance.AcceptAsync(user.Id, overrun.Id, false));

        Assert.Equal(10_000, accepted.BudgetInCents);
        Assert.Equal(10_000, (await ReadCategoryAsync(databaseContext, user.Id, "Alimentation")).MonthlyBudgetInCents);
        var answered = await databaseContext.SavingsSuggestions.AsNoTracking().Where(row => row.UserId == user.Id).ToListAsync();
        var acceptedRow = answered.Single(row => row.Id == overrun.Id);
        var ignoredRow = answered.Single(row => row.Id == savings.Id);
        Assert.Equal((SuggestionStatus.Accepted, (long?)15_000), (acceptedRow.Status, acceptedRow.ReferenceInCents));
        Assert.Equal((SuggestionStatus.Ignored, (long?)25_000), (ignoredRow.Status, ignoredRow.ReferenceInCents));
        Assert.Empty((await list.ListAsync(user.Id)).Suggestions);

        await SaveTransactionsAsync(databaseContext, CreateTransaction(account.Id, food.Id, "novembre", amountInCents: -12_000, date: new DateOnly(2026, 11, 10)));
        clock.Advance(TimeSpan.FromDays(30));
        await calculation.CalculateAsync(user.Id, October.AddMonths(1));

        var measured = await databaseContext.RealizedSavings.AsNoTracking().SingleAsync(row => row.SuggestionId == overrun.Id);
        Assert.Equal((October.AddMonths(1), 3_000), (measured.Month, measured.AmountInCents));
        Assert.Equal(3_000, (await list.ListAsync(user.Id)).SavedInCents);
    }

    // La tâche de fond trouve les comptes confirmés, hors suppression, qui ont au moins une opération et dont le mois attend
    // son calcul, dans l'ordre de leur uuid, à partir de celui qui suit le dernier lu. La base compare les uuid elle-même.
    [Fact]
    public async Task UsersToCalculateAreFoundInUuidOrderAfterTheLastOneRead()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var first = await SaveUserWithTransactionAsync(databaseContext, "test-suggestions-tache-1@exemple.test", true);
        var second = await SaveUserWithTransactionAsync(databaseContext, "test-suggestions-tache-2@exemple.test", true);
        var unconfirmed = await SaveUserWithTransactionAsync(databaseContext, "test-suggestions-tache-3@exemple.test", false);
        var calculated = await SaveUserWithTransactionAsync(databaseContext, "test-suggestions-tache-4@exemple.test", true);
        await databaseContext.Users.Where(row => row.Id == calculated.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastSuggestionMonth, October));
        var deleting = await SaveUserWithTransactionAsync(databaseContext, "test-suggestions-tache-6@exemple.test", true);
        await databaseContext.Users.Where(row => row.Id == deleting.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletionRequestedAt, Now));
        var withoutTransaction = await SaveAccountAsync(databaseContext, "test-suggestions-tache-5@exemple.test");
        await SaveConnectionAsync(databaseContext, withoutTransaction.Id, "compte-sans-operation-" + Guid.NewGuid().ToString("N"));
        var repository = new SuggestionRepository(databaseContext);
        var ordered = new List<Guid> { first.Id, second.Id }.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();

        var dueUsers = await repository.FindUsersToCalculateAsync(October, null, 100_000);
        var afterFirst = await repository.FindUsersToCalculateAsync(October, ordered[0], 100_000);
        var afterSecond = await repository.FindUsersToCalculateAsync(October, ordered[1], 100_000);
        var nextMonth = await repository.FindUsersToCalculateAsync(October.AddMonths(1), null, 100_000);

        Assert.Equal(ordered, dueUsers.Where(ordered.Contains).ToList());
        Assert.DoesNotContain(unconfirmed.Id, dueUsers);
        Assert.DoesNotContain(calculated.Id, dueUsers);
        Assert.DoesNotContain(withoutTransaction.Id, dueUsers);
        Assert.DoesNotContain(deleting.Id, dueUsers);
        Assert.DoesNotContain(ordered[0], afterFirst);
        Assert.Contains(ordered[1], afterFirst);
        Assert.DoesNotContain(ordered[1], afterSecond);
        Assert.Contains(calculated.Id, nextMonth);
        Assert.Equal(dueUsers.OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList(), dueUsers);
    }

    // Enregistre un compte, confirmé ou non, avec une connexion et une opération d'octobre.
    private static async Task<User> SaveUserWithTransactionAsync(WalletFlowDatabaseContext databaseContext, string email, bool isEmailConfirmed)
    {
        var user = await SaveAccountAsync(databaseContext, email);

        if (!isEmailConfirmed)
        {
            await databaseContext.Users.Where(row => row.Id == user.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsEmailConfirmed, false));
        }

        var (_, account) = await SaveConnectionAsync(databaseContext, user.Id, "compte-" + Guid.NewGuid().ToString("N"));
        var food = await ReadCategoryAsync(databaseContext, user.Id, "Alimentation");
        await SaveTransactionsAsync(databaseContext, CreateTransaction(account.Id, food.Id, "octobre-" + Guid.NewGuid().ToString("N"), date: October.AddDays(2)));

        return user;
    }
}
