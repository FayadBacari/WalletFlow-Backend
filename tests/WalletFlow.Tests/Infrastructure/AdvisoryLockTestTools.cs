using Npgsql;
using WalletFlow.Infrastructure.Persistence;

namespace WalletFlow.Tests.Infrastructure;

// Outils des tests des verrous consultatifs, sur la vraie base. Chaque test prend sa propre clé : les tests ne se gênent pas entre
// eux, ni une API qui tournerait sur la même base.
public static class AdvisoryLockTestTools
{
    // Tire une clé de verrou au hasard.
    public static long NewKey()
    {
        return Random.Shared.NextInt64();
    }

    // Crée un verrou sur la base des tests.
    public static AdvisoryLock CreateLock(long key)
    {
        return new AdvisoryLock(LocalTestDatabase.ReadConnectionString(), key);
    }

    // Donne le processus de la base qui tient ce verrou en ce moment, ou null s'il est libre.
    public static async Task<int?> FindHolderAsync(long key)
    {
        await using var connection = new NpgsqlConnection(LocalTestDatabase.ReadConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT pid FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 1 "
                + "AND classid = (@high)::oid AND objid = (@low)::oid",
            connection);
        command.Parameters.AddWithValue("high", (key >> 32) & 0xFFFFFFFF);
        command.Parameters.AddWithValue("low", key & 0xFFFFFFFF);

        return await command.ExecuteScalarAsync() as int?;
    }

    // Coupe la session de la base qui tient ce verrou, comme une connexion perdue. Le verrou part avec elle.
    public static async Task TerminateHolderAsync(long key)
    {
        var holder = await FindHolderAsync(key) ?? throw new InvalidOperationException("Personne ne tient ce verrou.");
        await using var connection = new NpgsqlConnection(LocalTestDatabase.ReadConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", connection);
        command.Parameters.AddWithValue("pid", holder);

        Assert.Equal(true, await command.ExecuteScalarAsync());
    }

    // Attend qu'une condition lue dans la base devienne vraie, 5 secondes au plus.
    public static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var checkNumber = 1; checkNumber <= 100; checkNumber++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        Assert.True(await condition(), "La condition attendue n'est jamais devenue vraie.");
    }
}
