using WalletFlow.Application.Security;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Application;

// Vérifie le plafond des mots de passe redemandés dans une session (SS §2 et §6) : 10 vérifications par heure et par compte,
// comptées avant le calcul, bonnes ou mauvaises, toutes les actions sensibles ensemble.
public class SessionPasswordCheckTests
{
    private const string Password = "Mot-De-Passe-Valide-1";

    private readonly FakeTimeProvider clock = new FakeTimeProvider();
    private readonly FakePasswordHasher passwordHasher = new FakePasswordHasher();
    private readonly FakeAttemptCounter counter;
    private readonly SessionPasswordCheck check;

    // Crée la vérification, sur l'horloge et le compteur des tests.
    public SessionPasswordCheckTests()
    {
        counter = new FakeAttemptCounter(clock);
        check = new SessionPasswordCheck(passwordHasher, counter);
    }

    [Fact]
    public async Task TenChecksAreMadeThenTheEleventhIsRefusedWithoutAnyCalculation()
    {
        var accountId = Guid.NewGuid();
        var passwordHash = FakePasswordHasher.HashPrefix + Password;

        for (var checkNumber = 1; checkNumber <= AttemptLimits.PasswordCheckPerAccount.Maximum; checkNumber++)
        {
            var password = checkNumber % 2 == 0 ? Password : "Mauvais-Mot-De-Passe-1";
            var expected = checkNumber % 2 == 0 ? SessionPasswordCheckOutcome.Right : SessionPasswordCheckOutcome.Wrong;
            Assert.Equal(expected, await check.CheckAsync(accountId, password, passwordHash));
        }

        var verifiedBefore = passwordHasher.VerifiedPasswordCount;

        Assert.Equal(SessionPasswordCheckOutcome.TooManyChecks, await check.CheckAsync(accountId, Password, passwordHash));
        Assert.Equal(verifiedBefore, passwordHasher.VerifiedPasswordCount);
        Assert.All(counter.CountedAttempts, attempt => Assert.Equal((AttemptLimits.PasswordCheckPerAccount.Name, accountId.ToString()), attempt));
    }

    // Chaque compte a son plafond, et la fenêtre glissante d'une heure le rend.
    [Fact]
    public async Task EachAccountHasItsOwnLimitAndTheHourGivesItBack()
    {
        var accountId = Guid.NewGuid();
        var passwordHash = FakePasswordHasher.HashPrefix + Password;

        for (var checkNumber = 1; checkNumber <= AttemptLimits.PasswordCheckPerAccount.Maximum; checkNumber++)
        {
            await check.CheckAsync(accountId, Password, passwordHash);
        }

        Assert.Equal(SessionPasswordCheckOutcome.Right, await check.CheckAsync(Guid.NewGuid(), Password, passwordHash));
        Assert.Equal(SessionPasswordCheckOutcome.TooManyChecks, await check.CheckAsync(accountId, Password, passwordHash));

        clock.Advance(AttemptLimits.PasswordCheckPerAccount.Window);

        Assert.Equal(SessionPasswordCheckOutcome.Right, await check.CheckAsync(accountId, Password, passwordHash));
    }
}
