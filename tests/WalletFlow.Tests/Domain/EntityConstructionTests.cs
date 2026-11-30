using System.Net;
using System.Text;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.BagsAndSuggestions;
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

    [Fact]
    public void NewAccountIsUnconfirmedWithoutTwoFactorAndKeepsItsTermsAcceptance()
    {
        var account = new User("visiteur@exemple.test", "$argon2id$empreinte", Terms);

        Assert.False(account.IsEmailConfirmed);
        Assert.False(account.IsTwoFactorEnabled);
        Assert.Null(account.EncryptedTotpSecret);
        Assert.Null(account.LockoutEndsAt);
        Assert.Equal(("2026-11-23", (DateTime?)Now), (account.TermsVersion, account.TermsAcceptedAt));
    }

    [Theory]
    [InlineData("Majuscules@Exemple.test")]
    [InlineData(" visiteur@exemple.test")]
    [InlineData("pas-une-adresse")]
    public void AccountRefusesAnAddressThatIsNotInItsSavedForm(string email)
    {
        Assert.Throws<ArgumentException>(() => new User(email, "$argon2id$empreinte", Terms));
    }

    [Fact]
    public void AccountRefusesAnEmptyPasswordHash()
    {
        Assert.Throws<ArgumentException>(() => new User("visiteur@exemple.test", "", Terms));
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
    public void SessionsDevicesAndLinksRefuseAnythingButASha256Hash(string hash)
    {
        Assert.Throws<ArgumentException>(() => new UserSession(hash, UserId, Now));
        Assert.Throws<ArgumentException>(() => new Device(hash, UserId, Now));
        Assert.Throws<ArgumentException>(() => new EmailToken(EmailTokenType.AccountUnlock, hash, Now, UserId));
    }

    [Fact]
    public void NewSessionOpensAndServesAtTheSameMoment()
    {
        var session = new UserSession(TokenHash, UserId, Now);

        Assert.Equal((Now, Now), (session.CreatedAt, session.LastActivityAt));
        Assert.True(session.IsActiveAt(Now));
    }

    [Fact]
    public void OnlyAnEmailChangeLinkCarriesANewAddress()
    {
        Assert.Throws<ArgumentException>(() => new EmailToken(EmailTokenType.EmailChange, TokenHash, Now, UserId));
        Assert.Throws<ArgumentException>(() => new EmailToken(EmailTokenType.PasswordRecovery, TokenHash, Now, UserId, "autre@exemple.test"));
        Assert.Throws<ArgumentException>(() => new EmailToken(EmailTokenType.EmailChange, TokenHash, Now, UserId, "Autre@Exemple.test"));

        var link = new EmailToken(EmailTokenType.EmailChange, TokenHash, Now, UserId, "autre@exemple.test");
        Assert.Equal("autre@exemple.test", link.NewEmail);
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

    [Fact]
    public void MovementLinksTwoDifferentSidesAndASuggestionComesFromAvailableMoney()
    {
        var bagId = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => new BagMovement(100, Now, null, null));
        Assert.Throws<ArgumentException>(() => new BagMovement(100, Now, bagId, bagId));
        Assert.Throws<ArgumentException>(() => new BagMovement(0, Now, null, bagId));
        Assert.Throws<ArgumentException>(() => new BagMovement(100, Now, Guid.NewGuid(), bagId, Guid.NewGuid()));

        var movement = new BagMovement(100, Now, null, bagId, Guid.NewGuid());
        Assert.Equal(bagId, movement.DestinationBagId);
    }

    [Fact]
    public void SuggestionTargetsACategoryOnlyForAnOverrunOnTheFirstDayOfAMonth()
    {
        var month = new DateOnly(2026, 10, 1);

        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.CategoryOverrun, month, 100, UserId, null));
        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.UnallocatedMoney, month, 100, UserId, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.UnallocatedMoney, new DateOnly(2026, 10, 2), 100, UserId, null));
        Assert.Throws<ArgumentException>(() => new SavingsSuggestion(SuggestionRule.UnallocatedMoney, month, 0, UserId, null));

        var suggestion = new SavingsSuggestion(SuggestionRule.UnallocatedMoney, month, 100, UserId, null);
        Assert.Equal((SuggestionStatus.Proposed, (DateTime?)null), (suggestion.Status, suggestion.StatusChangedAt));
    }

    [Fact]
    public void RuleCategoryBagAndOperationRefuseWhatTheDatabaseRefuses()
    {
        Assert.Throws<ArgumentException>(() => new CategorizationRule("cb carrefour", Guid.NewGuid(), UserId));
        Assert.Throws<ArgumentException>(() => new CategorizationRule("CB CARREFOUR", Guid.NewGuid(), Guid.Empty));
        Assert.Throws<ArgumentException>(() => new Category("", UserId));
        Assert.Throws<ArgumentException>(() => new Bag(new string('a', 51), UserId));
        Assert.Throws<ArgumentException>(() => new BankTransaction("operation", new DateOnly(1999, 12, 31), "CB", -100, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new BankTransaction("operation", new DateOnly(2026, 11, 2), "CB", 0, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new BankConnection("", "Banque", Now, UserId));

        var rule = new CategorizationRule("CB CARREFOUR", Guid.NewGuid(), UserId);
        Assert.Equal(UserId, rule.UserId);
    }

    [Fact]
    public void CleanedCodeIgnoresBlanksAndDashesAndReadsConfusedLettersAsDigits()
    {
        var nonBreakingSpace = ((char)0x00A0).ToString();
        var minusSign = ((char)0x2212).ToString();
        var enDash = ((char)0x2013).ToString();

        Assert.Equal("123456", TwoFactorAuthenticationRules.CleanCode("123" + nonBreakingSpace + "456"));
        Assert.Equal("ABCDE0FGH1", TwoFactorAuthenticationRules.CleanCode("abcde" + enDash + "ofgh" + minusSign + "l"));
        Assert.Equal("101", TwoFactorAuthenticationRules.CleanCode("i o L"));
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
