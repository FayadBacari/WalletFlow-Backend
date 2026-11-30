using Microsoft.EntityFrameworkCore;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Infrastructure.Persistence;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie sur la vraie base qu'un enregistrement en panne n'écrit rien et oublie les changements en attente : réutilisé après la
// panne, le même accès à la base ne les enverra jamais avec d'autres.
public class EntityFrameworkDatabaseUnitOfWorkTests
{
    [Fact]
    public async Task FailedSaveForgetsThePendingChanges()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, "unite-de-travail-panne@exemple.test");
        databaseContext.Categories.Add(new Category("Vacances", account.Id));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new EntityFrameworkDatabaseUnitOfWork(databaseContext).TrySaveChangesAsync(new CancellationToken(true)));

        Assert.Empty(databaseContext.ChangeTracker.Entries());
        Assert.True(await new EntityFrameworkDatabaseUnitOfWork(databaseContext).TrySaveChangesAsync());
        Assert.False(await databaseContext.Categories.AnyAsync(category => category.UserId == account.Id && category.Name == "Vacances"));
    }
}
