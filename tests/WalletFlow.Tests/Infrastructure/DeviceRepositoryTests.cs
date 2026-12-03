using System.Net;
using Microsoft.EntityFrameworkCore;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Persistence.Repositories;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie les appareils (installations de l'application) dans la vraie base PostgreSQL locale,
// avec l'utilisateur de l'API. Chaque test travaille dans une transaction annulée à la fin : la base reste vide.
public class DeviceRepositoryTests
{
    private static readonly DateTime Now = new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc);

    // Enregistre un nouveau profil Keycloak avec cette adresse, puis oublie les objets gardés en mémoire.
    private static async Task<User> SaveProfileAsync(
        WalletFlowDatabaseContext databaseContext,
        string emailAddress)
    {
        var newAccount = new User { Email = emailAddress, KeycloakSubject = Guid.NewGuid() };
        databaseContext.Users.Add(newAccount);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();

        return newAccount;
    }

    [Fact]
    public async Task DeviceTokenBelongsOnlyToItsOwnAccount()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new DeviceRepository(databaseContext);
        var firstAccount = await SaveProfileAsync(databaseContext, "test-appareil-premier@exemple.test");
        var secondAccount = await SaveProfileAsync(databaseContext, "test-appareil-second@exemple.test");
        var deviceTokenHash = new string('c', 64);
        databaseContext.Devices.Add(new Device { DeviceToken = deviceTokenHash, UserId = firstAccount.Id, LastUsedAt = Now });
        await databaseContext.SaveChangesAsync();

        Assert.True(await repository.DeviceBelongsToAccountAsync(deviceTokenHash, firstAccount.Id));
        Assert.False(await repository.DeviceBelongsToAccountAsync(deviceTokenHash, secondAccount.Id));
        Assert.False(await repository.DeviceBelongsToAccountAsync(new string('d', 64), firstAccount.Id));
    }

    // Ajoute directement un appareil de ce compte, utilisé à cette date.
    private static async Task<Device> SaveDeviceAsync(WalletFlowDatabaseContext databaseContext, User account, DateTime lastUsedAt)
    {
        var device = new Device { DeviceToken = Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()) + new string('0', 32), UserId = account.Id, LastUsedAt = lastUsedAt };
        databaseContext.Devices.Add(device);
        await databaseContext.SaveChangesAsync();

        return device;
    }

    // SS §3 : un nouvel appareil de trop fait oublier les moins récemment utilisés du compte, et seulement les siens.
    [Fact]
    public async Task OldestDevicesAreForgottenBeyondTheKeptCount()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new DeviceRepository(databaseContext);
        var account = await SaveProfileAsync(databaseContext, "test-appareil-plafond@exemple.test");
        var other = await SaveProfileAsync(databaseContext, "test-appareil-plafond-autre@exemple.test");
        var oldest = await SaveDeviceAsync(databaseContext, account, Now.AddDays(-3));
        var middle = await SaveDeviceAsync(databaseContext, account, Now.AddDays(-2));
        var newest = await SaveDeviceAsync(databaseContext, account, Now.AddDays(-1));
        var otherDevice = await SaveDeviceAsync(databaseContext, other, Now.AddDays(-30));

        await repository.PrepareOldestDevicesRemovalAsync(account.Id, 2);
        await databaseContext.SaveChangesAsync();

        var keptIds = await databaseContext.Devices.Select(device => device.Id).ToListAsync();
        Assert.DoesNotContain(oldest.Id, keptIds);
        Assert.Contains(middle.Id, keptIds);
        Assert.Contains(newest.Id, keptIds);
        Assert.Contains(otherDevice.Id, keptIds);
    }

    // Une connexion depuis un appareil connu note sa date, sur l'appareil de ce compte seulement, et la date ne recule jamais.
    [Fact]
    public async Task ConnectionFromAKnownDeviceIsNoted()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new DeviceRepository(databaseContext);
        var account = await SaveProfileAsync(databaseContext, "test-appareil-connexion@exemple.test");
        var other = await SaveProfileAsync(databaseContext, "test-appareil-connexion-autre@exemple.test");
        var device = await SaveDeviceAsync(databaseContext, account, Now.AddDays(-5));

        await repository.PrepareDeviceUseAsync(device.DeviceToken, other.Id, Now);
        await repository.PrepareDeviceUseAsync(device.DeviceToken, account.Id, Now.AddDays(-10));
        await databaseContext.SaveChangesAsync();
        var unchanged = await databaseContext.Devices.AsNoTracking().SingleAsync(saved => saved.Id == device.Id);
        await repository.PrepareDeviceUseAsync(device.DeviceToken, account.Id, Now);
        await databaseContext.SaveChangesAsync();
        var noted = await databaseContext.Devices.AsNoTracking().SingleAsync(saved => saved.Id == device.Id);

        Assert.Equal((Now.AddDays(-5), Now), (unchanged.LastUsedAt, noted.LastUsedAt));
    }

    // SS §3 : le nettoyage oublie les appareils inutilisés depuis la date, sauf le plus récent de chaque compte : un compte qui n'a
    // qu'un vieil appareil le garde, et sa prochaine connexion d'ailleurs déclenche encore l'alerte « nouvel appareil ».
    [Fact]
    public async Task ForgottenDevicesAreErasedExceptTheMostRecentOfEachAccount()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new DeviceRepository(databaseContext);
        var account = await SaveProfileAsync(databaseContext, "test-appareil-oubli@exemple.test");
        var lonely = await SaveProfileAsync(databaseContext, "test-appareil-oubli-seul@exemple.test");
        var forgotten = await SaveDeviceAsync(databaseContext, account, Now.AddYears(-2));
        var alsoOld = await SaveDeviceAsync(databaseContext, account, Now.AddYears(-1).AddDays(-1));
        var recent = await SaveDeviceAsync(databaseContext, account, Now.AddDays(-1));
        var lonelyDevice = await SaveDeviceAsync(databaseContext, lonely, Now.AddYears(-3));

        await repository.DeleteForgottenDevicesAsync(Now.AddYears(-1));

        var keptIds = await databaseContext.Devices.Select(device => device.Id).ToListAsync();
        Assert.DoesNotContain(forgotten.Id, keptIds);
        Assert.DoesNotContain(alsoOld.Id, keptIds);
        Assert.Contains(recent.Id, keptIds);
        Assert.Contains(lonelyDevice.Id, keptIds);
    }

    // Quand le compte disparaît, ses appareils partent avec lui (MPD).
    [Fact]
    public async Task ErasingTheAccountErasesItsDevices()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var savedAccount = await SaveProfileAsync(databaseContext, "test-appareil-compte-efface@exemple.test");
        databaseContext.Devices.Add(new Device { DeviceToken = new string('f', 64), UserId = savedAccount.Id, LastUsedAt = Now });
        await databaseContext.SaveChangesAsync();

        await databaseContext.Users
            .Where(row => row.Id == savedAccount.Id)
            .ExecuteDeleteAsync();

        Assert.Equal(0, await databaseContext.Devices.CountAsync(row => row.UserId == savedAccount.Id));
    }
}
