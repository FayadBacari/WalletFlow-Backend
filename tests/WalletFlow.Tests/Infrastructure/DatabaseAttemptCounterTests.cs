using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Security;
using WalletFlow.Infrastructure.Persistence.Waiting;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie sur la vraie base le compte des essais des limites de débit (SS §6) : une fenêtre glissante qui part du premier essai,
// un compteur par limite et par valeur comptée, aucun dépassement même entre plusieurs instances de l'API, et rien en clair.
public class DatabaseAttemptCounterTests
{
    private static readonly AttemptLimit ThreePerHour = new AttemptLimit("limite-des-tests", 3, TimeSpan.FromHours(1));

    private readonly FakeTimeProvider clock = new FakeTimeProvider();

    // Une valeur comptée propre à chaque appel : les tests passent en même temps sur la même base.
    private static string NewKey()
    {
        return "valeur-" + Guid.NewGuid().ToString("N") + "@exemple.test";
    }

    [Fact]
    public async Task ThreeAttemptsPassThenTheFourthIsRefusedUntilTheFirstLeavesTheWindow()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var counter = new DatabaseAttemptCounter(databaseContext, clock);
        var key = NewKey();
        var firstAt = clock.GetUtcNow().UtcDateTime;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.True((await counter.TryCountAsync(ThreePerHour, key)).IsAccepted);
            clock.Advance(TimeSpan.FromMinutes(10));
        }

        var refused = await counter.TryCountAsync(ThreePerHour, key);
        Assert.Equal(new AttemptCount(false, firstAt + ThreePerHour.Window), refused);

        clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        Assert.False((await counter.TryCountAsync(ThreePerHour, key)).IsAccepted);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await counter.TryCountAsync(ThreePerHour, key)).IsAccepted);
    }

    // Les essais refusés ne comptent pas : ils ne prolongent pas le blocage.
    [Fact]
    public async Task RefusedAttemptsDoNotExtendTheWindow()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var counter = new DatabaseAttemptCounter(databaseContext, clock);
        var key = NewKey();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await counter.TryCountAsync(ThreePerHour, key);
        }

        for (var refusedAttempt = 1; refusedAttempt <= 5; refusedAttempt++)
        {
            clock.Advance(TimeSpan.FromMinutes(10));
            await counter.TryCountAsync(ThreePerHour, key);
        }

        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True((await counter.TryCountAsync(ThreePerHour, key)).IsAccepted);
    }

    // Chaque limite et chaque valeur a son compteur : les téléchargements d'un utilisateur ne bloquent ni ceux d'un autre, ni la
    // mise à jour des comptes du même utilisateur.
    [Fact]
    public async Task EachLimitAndEachValueHasItsOwnCount()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var counter = new DatabaseAttemptCounter(databaseContext, clock);
        var key = NewKey();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await counter.TryCountAsync(AttemptLimits.DataExportPerUser, key);
        }

        Assert.False((await counter.TryCountAsync(AttemptLimits.DataExportPerUser, key)).IsAccepted);
        Assert.True((await counter.TryCountAsync(AttemptLimits.DataExportPerUser, NewKey())).IsAccepted);
        Assert.True((await counter.TryCountAsync(AttemptLimits.BankUpdatePerUser, key)).IsAccepted);
    }

    // SS §7 : la base ne garde que l'empreinte de la limite et de la valeur, jamais l'adresse.
    [Fact]
    public async Task OnlyAHashOfTheCountedValueIsKept()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var key = NewKey();

        await new DatabaseAttemptCounter(databaseContext, clock).TryCountAsync(ThreePerHour, key);

        var savedKey = await databaseContext.CountedAttempts.AsNoTracking()
            .Where(row => row.KeyHash == DatabaseAttemptCounter.KeyHashOf(ThreePerHour, key))
            .Select(row => row.KeyHash)
            .SingleAsync();
        Assert.Matches("^[0-9a-f]{64}$", savedKey);
        Assert.DoesNotContain("exemple", savedKey, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AttemptsOlderThanADayAreDeleted()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var counter = new DatabaseAttemptCounter(databaseContext, clock);
        var key = NewKey();
        await counter.TryCountAsync(ThreePerHour, key);

        clock.Advance(DatabaseAttemptCounter.KeptAttempts - TimeSpan.FromSeconds(1));
        await counter.DeleteOldAttemptsAsync();
        Assert.True(await databaseContext.CountedAttempts.AnyAsync(row => row.KeyHash == DatabaseAttemptCounter.KeyHashOf(ThreePerHour, key)));
        clock.Advance(TimeSpan.FromSeconds(2));

        Assert.True(await counter.DeleteOldAttemptsAsync() >= 1);
        Assert.False(await databaseContext.CountedAttempts.AnyAsync(row => row.KeyHash == DatabaseAttemptCounter.KeyHashOf(ThreePerHour, key)));
    }

    // SS §6 : 30 essais simultanés, chacun avec son propre accès à la base comme sur plusieurs instances, n'en acceptent que 3.
    [Fact]
    public async Task SimultaneousAttemptsFromSeveralInstancesNeverExceedTheLimit()
    {
        var key = NewKey();

        try
        {
            var counts = await Task.WhenAll(Enumerable.Range(1, 30).Select(async _ =>
            {
                await using var databaseContext = CreateDatabaseContext();
                return await new DatabaseAttemptCounter(databaseContext, clock).TryCountAsync(ThreePerHour, key);
            }));

            Assert.Equal(3, counts.Count(count => count.IsAccepted));
        }
        finally
        {
            await using var databaseContext = CreateDatabaseContext();
            await databaseContext.CountedAttempts.Where(row => row.KeyHash == DatabaseAttemptCounter.KeyHashOf(ThreePerHour, key)).ExecuteDeleteAsync();
        }
    }
}
