using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Domain;

// Vérifie qu'une stratégie d'économies ne reçoit qu'une seule réponse, son budget proposé, ce qui la rend mesurable, et le
// repère du dernier mois calculé (GR Stratégies, DD §3, §7 et §8).
public class SavingsSuggestionTests
{
    private static readonly DateTime Now = new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc);

    // Crée une stratégie proposée, avec ou sans référence.
    private static SavingsSuggestion CreateProposed(
        SuggestionRule rule = SuggestionRule.InsufficientSavings,
        Guid? categoryId = null,
        long? referenceInCents = 20_000)
    {
        return new SavingsSuggestion
        {
            Rule = rule,
            Month = new DateOnly(2026, 10, 1),
            MonthlySavingsInCents = 5_000,
            ReferenceInCents = referenceInCents,
            UserId = Guid.NewGuid(),
            CategoryId = categoryId
        };
    }

    [Fact]
    public void AcceptanceAndDismissalAreDated()
    {
        var accepted = CreateProposed();
        var ignored = CreateProposed();

        accepted.Accept(Now);
        ignored.Ignore(Now.AddMinutes(1));

        Assert.Equal(SuggestionStatus.Accepted, accepted.Status);
        Assert.Equal(Now, accepted.StatusChangedAt);
        Assert.Equal(SuggestionStatus.Ignored, ignored.Status);
        Assert.Equal(Now.AddMinutes(1), ignored.StatusChangedAt);
    }

    // Une stratégie acceptée ou ignorée ne change plus : une seconde réponse est refusée, et la première reste.
    [Fact]
    public void SecondAnswerIsRefused()
    {
        var accepted = CreateProposed();
        var ignored = CreateProposed();
        accepted.Accept(Now);
        ignored.Ignore(Now);

        Assert.Throws<InvalidOperationException>(() => accepted.Ignore(Now.AddDays(1)));
        Assert.Throws<InvalidOperationException>(() => accepted.Accept(Now.AddDays(1)));
        Assert.Throws<InvalidOperationException>(() => ignored.Accept(Now.AddDays(1)));
        Assert.Equal(SuggestionStatus.Accepted, accepted.Status);
        Assert.Equal(Now, accepted.StatusChangedAt);
        Assert.Equal(SuggestionStatus.Ignored, ignored.Status);
    }

    // Seule une stratégie de dépassement encore proposée et sans catégorie est retirée : sa catégorie a été supprimée.
    [Fact]
    public void OnlyAnUnansweredOverrunWithoutCategoryIsWithdrawn()
    {
        var withdrawn = CreateProposed(SuggestionRule.CategoryOverrun);
        var withCategory = CreateProposed(SuggestionRule.CategoryOverrun, Guid.NewGuid());
        var accepted = CreateProposed(SuggestionRule.CategoryOverrun);
        accepted.Accept(Now);

        Assert.True(withdrawn.IsWithdrawn());
        Assert.False(withCategory.IsWithdrawn());
        Assert.False(accepted.IsWithdrawn());
        Assert.False(CreateProposed(SuggestionRule.InsufficientSavings).IsWithdrawn());
    }

    // Seul un dépassement avec sa référence propose un budget : 200 € dépensés et 50 € à économiser donnent 150 €.
    [Fact]
    public void OnlyAnOverrunWithItsReferenceProposesABudget()
    {
        Assert.Equal(15_000, CreateProposed(SuggestionRule.CategoryOverrun, Guid.NewGuid()).FindProposedBudget());
        Assert.Null(CreateProposed(SuggestionRule.CategoryOverrun, Guid.NewGuid(), null).FindProposedBudget());
        Assert.Null(CreateProposed(SuggestionRule.InsufficientSavings).FindProposedBudget());
    }

    // DD §7 : seule une stratégie acceptée, avec sa référence, et pour un dépassement avec sa catégorie, se mesure.
    [Fact]
    public void OnlyAnAcceptedStrategyWithItsReferenceIsMeasurable()
    {
        var measurable = new List<SavingsSuggestion>
        {
            CreateProposed(SuggestionRule.CategoryOverrun, Guid.NewGuid()),
            CreateProposed(SuggestionRule.InsufficientSavings),
        };
        var notMeasurable = new List<SavingsSuggestion>
        {
            CreateProposed(SuggestionRule.CategoryOverrun, null),
            CreateProposed(SuggestionRule.InsufficientSavings, null, null),
        };
        foreach (var suggestion in measurable.Concat(notMeasurable))
        {
            suggestion.Accept(Now);
        }

        var ignored = CreateProposed();
        ignored.Ignore(Now);

        Assert.All(measurable, suggestion => Assert.True(suggestion.IsMeasurable()));
        Assert.All(notMeasurable, suggestion => Assert.False(suggestion.IsMeasurable()));
        Assert.False(ignored.IsMeasurable());
        Assert.False(CreateProposed().IsMeasurable());
    }

    // Le repère n'avance que vers un mois plus récent, toujours un premier jour de mois.
    [Fact]
    public void SuggestionMonthOnlyMovesForward()
    {
        var user = new User { Email = "repere@exemple.test", PasswordHash = "empreinte-de-test" };

        Assert.Null(user.LastSuggestionMonth);
        user.NoteSuggestionMonth(new DateOnly(2026, 9, 1));
        user.NoteSuggestionMonth(new DateOnly(2026, 10, 1));

        Assert.Equal(new DateOnly(2026, 10, 1), user.LastSuggestionMonth);
        Assert.Throws<ArgumentException>(() => user.NoteSuggestionMonth(new DateOnly(2026, 10, 1)));
        Assert.Throws<ArgumentException>(() => user.NoteSuggestionMonth(new DateOnly(2026, 9, 1)));
        Assert.Throws<ArgumentException>(() => user.NoteSuggestionMonth(new DateOnly(2026, 11, 15)));
        Assert.Equal(new DateOnly(2026, 10, 1), user.LastSuggestionMonth);
    }
}
