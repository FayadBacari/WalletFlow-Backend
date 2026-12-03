using System.Net;
using System.Text;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Domain;

// Vérifie que le code de l'application ne peut créer aucune entité invalide : chaque constructeur refuse ce que la base
// refuserait, et une entité créée est toujours dans un état permis (inspection du 22 novembre 2026).
public class EntityConstructionTests
{
    private const string TokenHash = FakeSecureTokenGenerator.FixedHash;
    private static readonly DateTime Now = new DateTime(2026, 11, 23, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly TermsAcceptance Terms = new TermsAcceptance("2026-11-23", Now);

    [Theory]
    [InlineData("Majuscules@Exemple.test")]
    [InlineData(" visiteur@exemple.test")]
    [InlineData("pas-une-adresse")]
    public void AccountRefusesAnAddressThatIsNotInItsSavedForm(string email)
    {
        Assert.Throws<ArgumentException>(() => new User(Guid.NewGuid(), email, Terms));
    }

    // Un profil naît de son compte Keycloak, avec l'acceptation des CGU qu'il vient de donner ; un identifiant vide est refusé.
    [Fact]
    public void NewProfileKeepsItsKeycloakAccountAndItsTermsAcceptance()
    {
        var subject = Guid.NewGuid();
        var profile = new User(subject, "utilisateur@exemple.test", Terms);

        Assert.Equal((subject, "utilisateur@exemple.test", "2026-11-23", (DateTime?)Now, (DateTime?)null),
            (profile.KeycloakSubject, profile.Email, profile.TermsVersion, profile.TermsAcceptedAt, profile.DeletionRequestedAt));
        Assert.Throws<ArgumentException>(() => new User(Guid.Empty, "utilisateur@exemple.test", Terms));
    }

    [Theory]
    [InlineData("")]
    [InlineData("version-beaucoup-trop-longue")]
    public void TermsAcceptanceRefusesAnEmptyOrTooLongVersion(string version)
    {
        Assert.Throws<ArgumentException>(() => new TermsAcceptance(version, Now));
    }

    [Theory]
    [InlineData("empreinte-trop-courte")]
    [InlineData("D446DB8934B1C1031A34FEF28F38F1C007D888F3FAC2F1B992D58440DA01404E")]
    public void DevicesAndLinksRefuseAnythingButASha256Hash(string hash)
    {
        Assert.Throws<ArgumentException>(() => new Device(hash, UserId, Now));
        Assert.Throws<ArgumentException>(() => new EmailToken(EmailTokenType.TwoFactorDeactivation, hash, Now, UserId));
    }

    [Fact]
    public void OnlyAnAdministratorActionTargetsAnAccount()
    {
        Assert.Throws<ArgumentException>(() =>
            new SecurityEvent(SecurityEventType.Login, SecurityEventResult.Success, Now, UserId, IPAddress.Loopback, Guid.NewGuid()));

        var action = new SecurityEvent(SecurityEventType.AdminAction, SecurityEventResult.Success, Now, UserId, IPAddress.Loopback, Guid.NewGuid());
        var withoutTarget = action.WithoutTarget();
        var withoutAccount = action.WithoutAccount();

        Assert.Equal((action.Id, (Guid?)null, (Guid?)UserId), (withoutTarget.Id, withoutTarget.TargetUserId, withoutTarget.UserId));
        Assert.Equal((action.Id, (Guid?)null, (IPAddress?)null), (withoutAccount.Id, withoutAccount.UserId, withoutAccount.IpAddress));
    }

    // Une stratégie vise une catégorie seulement pour un dépassement, porte sur un premier jour de mois, et la dépense de
    // référence d'un dépassement vaut au moins son économie (ck_suggestion_reference). Celle de l'épargne peut être négative.
    [Fact]
    public void SuggestionTargetsACategoryOnlyForAnOverrunOnTheFirstDayOfAMonth()
    {
        var month = new DateOnly(2026, 10, 1);

        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.CategoryOverrun, month, 100, 100, UserId, null));
        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.InsufficientSavings, month, 100, 100, UserId, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.InsufficientSavings, new DateOnly(2026, 10, 2), 100, 100, UserId, null));
        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.InsufficientSavings, month, 0, 100, UserId, null));
        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.CategoryOverrun, month, 100, 99, UserId, Guid.NewGuid()));

        var suggestion = new SavingsSuggestion(SuggestionRule.InsufficientSavings, month, 100, -5_000, UserId, null);
        Assert.Equal((SuggestionStatus.Proposed, (DateTime?)null, (long?)-5_000), (suggestion.Status, suggestion.StatusChangedAt, suggestion.ReferenceInCents));
        var overrun = new SavingsSuggestion(SuggestionRule.CategoryOverrun, month, 100, 100, UserId, Guid.NewGuid());
        Assert.Equal((long?)100, overrun.ReferenceInCents);
    }

    // Une économie réalisée ne vient que d'une stratégie mesurable, pour un des 3 mois qui suivent son mois évalué, et va de
    // 0 à son économie mensuelle (ck_economie_montant, ck_economie_mois).
    [Fact]
    public void RealizedSavingComesFromAMeasurableStrategyInAMeasuredMonth()
    {
        var month = new DateOnly(2026, 10, 1);
        var proposed = new SavingsSuggestion(SuggestionRule.CategoryOverrun, month, 5_000, 20_000, UserId, Guid.NewGuid());
        var accepted = new SavingsSuggestion(SuggestionRule.CategoryOverrun, month, 5_000, 20_000, UserId, Guid.NewGuid());
        accepted.Accept(Now);

        Assert.Throws<InvalidOperationException>(() => new RealizedSaving(proposed, month.AddMonths(1), 1_000));
        Assert.Throws<ArgumentException>(() => new RealizedSaving(accepted, month, 1_000));
        Assert.Throws<ArgumentException>(() => new RealizedSaving(accepted, month.AddMonths(4), 1_000));
        Assert.Throws<ArgumentException>(() => new RealizedSaving(accepted, month.AddMonths(1).AddDays(1), 1_000));
        Assert.Throws<ArgumentException>(() => new RealizedSaving(accepted, month.AddMonths(1), -1));
        Assert.Throws<ArgumentException>(() => new RealizedSaving(accepted, month.AddMonths(1), 5_001));

        var saving = new RealizedSaving(accepted, month.AddMonths(3), 0);
        Assert.Equal((accepted.Id, month.AddMonths(3), 0), (saving.SuggestionId, saving.Month, saving.AmountInCents));
    }

    [Fact]
    public void RuleCategoryAndOperationRefuseWhatTheDatabaseRefuses()
    {
        Assert.Throws<ArgumentException>(() => new CategorizationRule("cb carrefour", Guid.NewGuid(), UserId));
        Assert.Throws<ArgumentException>(() => new CategorizationRule("CB CARREFOUR", Guid.NewGuid(), Guid.Empty));
        Assert.Throws<ArgumentException>(() => new Category("", UserId));
        Assert.Throws<ArgumentException>(() => new BankTransaction("operation", new DateOnly(1999, 12, 31), "CB", -100, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new BankTransaction("operation", new DateOnly(2026, 11, 2), "CB", 0, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new BankConnection("", "Banque", Now, UserId));

        var rule = new CategorizationRule("CB CARREFOUR", Guid.NewGuid(), UserId);
        Assert.Equal(UserId, rule.UserId);
    }

    [Theory]
    [InlineData(0x3164)]
    [InlineData(0x115F)]
    [InlineData(0x1160)]
    [InlineData(0xFFA0)]
    [InlineData(0x2800)]
    public void BlankLookingLettersCountAsInvisible(int codePoint)
    {
        var blank = new Rune(codePoint).ToString();

        Assert.True(InvisibleCharacters.AreIn("Courses" + blank));
        Assert.Equal("Courses", InvisibleCharacters.Remove("Cour" + blank + "ses"));
        Assert.False(ChosenNameRules.IsValid(blank));
    }
}
