using static WalletFlow.Tests.Infrastructure.AdvisoryLockTestTools;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie le verrou consultatif sur la vraie base : une seule connexion le tient, il se rend aussitôt, et il part avec une
// connexion perdue.
public class AdvisoryLockTests
{
    [Fact]
    public async Task OnlyOneConnectionHoldsTheLock()
    {
        var key = NewKey();
        await using var first = CreateLock(key);
        await using var second = CreateLock(key);

        Assert.True(await first.TryAcquireAsync());
        Assert.False(await second.TryAcquireAsync());
        Assert.NotNull(await FindHolderAsync(key));
    }

    // Rendu, le verrou se reprend aussitôt : sa connexion n'attend pas, verrou tenu, dans le pool de Npgsql.
    [Fact]
    public async Task ReleasedLockIsFreeAtOnce()
    {
        var key = NewKey();
        await using var first = CreateLock(key);
        await using var second = CreateLock(key);
        Assert.True(await first.TryAcquireAsync());

        await first.ReleaseAsync();

        Assert.Null(await FindHolderAsync(key));
        Assert.True(await second.TryAcquireAsync());
    }

    // Une connexion perdue a perdu son verrou : une autre connexion peut le prendre.
    [Fact]
    public async Task LostConnectionLosesTheLock()
    {
        var key = NewKey();
        await using var first = CreateLock(key);
        await using var second = CreateLock(key);
        Assert.True(await first.TryAcquireAsync());

        await TerminateHolderAsync(key);

        await WaitUntilAsync(() => second.TryAcquireAsync());
    }

    // Deux clés différentes ne se gênent pas.
    [Fact]
    public async Task DifferentKeysDoNotBlockEachOther()
    {
        await using var first = CreateLock(NewKey());
        await using var second = CreateLock(NewKey());

        Assert.True(await first.TryAcquireAsync());
        Assert.True(await second.TryAcquireAsync());
    }
}
