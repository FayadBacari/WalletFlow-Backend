using Microsoft.Extensions.Logging;
using Npgsql;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Tests.Fakes;
using WalletFlow.Tests.Infrastructure;

namespace WalletFlow.Tests.Api;

// Vérifie les verrous des tâches de fond sur la vraie base : deux instances de l'API ne font jamais le même passage ensemble,
// un verrou rendu se reprend aussitôt, chaque tâche a sa propre clé, et une base qui ne répond pas va au journal technique.
public sealed class DatabaseBackgroundTaskLocksTests : IDisposable
{
    private readonly MemoryLoggerProvider loggerProvider = new MemoryLoggerProvider();

    // Ferme le journal des tests (nom imposé par .NET).
    public void Dispose()
    {
        loggerProvider.Dispose();
    }

    // Crée les verrous d'une instance de l'API, sur cette base.
    private DatabaseBackgroundTaskLocks CreateLocks(string? connectionString = null)
    {
        var logger = new LoggerFactory(new ILoggerProvider[] { loggerProvider }).CreateLogger<DatabaseBackgroundTaskLocks>();

        return new DatabaseBackgroundTaskLocks(connectionString ?? LocalTestDatabase.ReadConnectionString(), logger);
    }

    // Un nom de tâche propre à ce test : aucune vraie tâche, ni aucun autre test, ne prend le même verrou.
    private static string NewTaskName()
    {
        return "TacheDeTest" + Guid.NewGuid().ToString("N");
    }

    [Fact]
    public async Task TwoInstancesNeverHoldTheSameTaskTogether()
    {
        var taskName = NewTaskName();
        var firstInstance = CreateLocks();
        var secondInstance = CreateLocks();

        await using var held = await firstInstance.TryTakeAsync(taskName);

        Assert.NotNull(held);
        Assert.Null(await secondInstance.TryTakeAsync(taskName));
        Assert.NotNull(await AdvisoryLockTestTools.FindHolderAsync(DatabaseBackgroundTaskLocks.KeyOf(taskName)));
    }

    [Fact]
    public async Task ReleasedTaskLockIsFreeAtOnceForAnotherInstance()
    {
        var taskName = NewTaskName();
        var firstInstance = CreateLocks();
        var secondInstance = CreateLocks();
        var held = await firstInstance.TryTakeAsync(taskName);

        await held!.DisposeAsync();

        await using var taken = await secondInstance.TryTakeAsync(taskName);
        Assert.NotNull(taken);
    }

    // Chaque tâche a sa clé, toujours la même : deux tâches ne se gênent pas, et deux instances calculent la même clé.
    [Fact]
    public async Task EachTaskHasItsOwnStableKey()
    {
        var locks = CreateLocks();

        await using var emails = await locks.TryTakeAsync(NewTaskName());
        await using var balances = await locks.TryTakeAsync(NewTaskName());

        Assert.NotNull(emails);
        Assert.NotNull(balances);
        Assert.Equal(DatabaseBackgroundTaskLocks.KeyOf("EmailRequestsBackgroundService"), DatabaseBackgroundTaskLocks.KeyOf("EmailRequestsBackgroundService"));
        Assert.NotEqual(DatabaseBackgroundTaskLocks.KeyOf("EmailRequestsBackgroundService"), DatabaseBackgroundTaskLocks.KeyOf("BankBalancesBackgroundService"));
    }

    // Une base qui ne répond pas : l'erreur remonte, pour que le passage échoue, et le journal technique dit quelle tâche.
    [Fact]
    public async Task UnreachableDatabaseIsWrittenToTheJournalAndRaised()
    {
        var builder = new NpgsqlConnectionStringBuilder(LocalTestDatabase.ReadConnectionString()) { Database = "base_absente_tests", Timeout = 3 };
        var locks = CreateLocks(builder.ConnectionString);

        await Assert.ThrowsAnyAsync<Exception>(() => locks.TryTakeAsync("TacheSansBase"));

        Assert.Contains(loggerProvider.Messages, message => message.Contains("TacheSansBase", StringComparison.Ordinal));
    }
}
