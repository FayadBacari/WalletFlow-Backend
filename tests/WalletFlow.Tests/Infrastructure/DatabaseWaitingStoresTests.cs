using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.BankConnections;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Persistence.Waiting;
using WalletFlow.Infrastructure.Security;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie sur la vraie base ce que l'API garde en attente : les connexions qui attendent leur code (SS §2 et §6), les secrets
// d'activation (GR Auth) et les autorisations bancaires commencées (SS §7). Toutes les instances de l'API les partagent : les
// tests simultanés passent chacun par leur propre accès à la base, comme deux instances. Les autres tests travaillent dans une
// transaction annulée à la fin.
public class DatabaseWaitingStoresTests
{
    private const string Fingerprint = "f00dcafef00dcafef00dcafef00dcafef00dcafef00dcafef00dcafef00dcafe";
    private static readonly int[] FiveCodeNumbers = { 1, 2, 3, 4, 5 };

    private readonly FakeTimeProvider clock = new FakeTimeProvider();

    // Une empreinte de jeton propre à chaque appel.
    private static string NewTokenHash()
    {
        return new FakeSecureTokenGenerator().HashToken(Guid.NewGuid().ToString());
    }

    // Une adresse propre à chaque appel : les tests passent en même temps sur la même base.
    private static string NewAddress()
    {
        return "attente-" + Guid.NewGuid().ToString("N") + "@exemple.test";
    }

    // Enregistre pour de bon un compte confirmé, pour les tests de plusieurs accès à la base. Son effacement emporte ses attentes.
    private static async Task<Guid> SaveCommittedAccountAsync()
    {
        await using var databaseContext = CreateDatabaseContext();

        return (await SaveConfirmedAccountAsync(databaseContext, NewAddress())).Id;
    }

    // Efface pour de bon ce compte.
    private static async Task DeleteCommittedAccountAsync(Guid accountId)
    {
        await using var databaseContext = CreateDatabaseContext();
        await databaseContext.Users.Where(row => row.Id == accountId).ExecuteDeleteAsync();
    }

    // --- Connexions qui attendent leur code

    [Fact]
    public async Task WaitingLoginGivesItsAccountItsFingerprintAndItsAttemptNumber()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingLoginStore(databaseContext, clock);
        var tokenHash = NewTokenHash();
        await store.SaveAsync(tokenHash, account.Id, Fingerprint);

        var first = await store.TryCountCodeAttemptAsync(tokenHash);
        var second = await store.TryCountCodeAttemptAsync(tokenHash);

        Assert.Equal((account.Id, Fingerprint, 1), (first!.AccountId, first.PasswordFingerprint, first.TriedCodeCount));
        Assert.Equal(2, second!.TriedCodeCount);
        Assert.Null(await store.TryCountCodeAttemptAsync(NewTokenHash()));
    }

    [Fact]
    public async Task SixthCodeOfAWaitingLoginFindsNothing()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingLoginStore(databaseContext, clock);
        var tokenHash = NewTokenHash();
        await store.SaveAsync(tokenHash, account.Id, Fingerprint);

        for (var attempt = 1; attempt <= TwoFactorAuthenticationRules.MaximumCodesPerLogin; attempt++)
        {
            Assert.NotNull(await store.TryCountCodeAttemptAsync(tokenHash));
        }

        Assert.Null(await store.TryCountCodeAttemptAsync(tokenHash));
    }

    [Fact]
    public async Task WaitingLoginEndsExactlyAfterFiveMinutesAndIsThenDeleted()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingLoginStore(databaseContext, clock);
        var tokenHash = NewTokenHash();
        await store.SaveAsync(tokenHash, account.Id, Fingerprint);

        clock.Advance(TwoFactorAuthenticationRules.WaitingLoginLifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(await store.TryCountCodeAttemptAsync(tokenHash));
        Assert.Equal(0, await store.DeleteExpiredAsync());
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(await store.TryCountCodeAttemptAsync(tokenHash));
        Assert.True(await store.DeleteExpiredAsync() >= 1);
        Assert.False(await databaseContext.WaitingLogins.AnyAsync(row => row.TokenHash == tokenHash));
    }

    [Fact]
    public async Task RemovedLoginFindsNothingAndRemovingItTwiceIsHarmless()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingLoginStore(databaseContext, clock);
        var tokenHash = NewTokenHash();
        await store.SaveAsync(tokenHash, account.Id, Fingerprint);

        await store.RemoveAsync(tokenHash);
        await store.RemoveAsync(tokenHash);

        Assert.Null(await store.TryCountCodeAttemptAsync(tokenHash));
    }

    // Chaque connexion a ses propres essais : un attaquant qui recommence n'use pas ceux du vrai propriétaire, et inversement.
    [Fact]
    public async Task TwoWaitingLoginsOfTheSameAccountHaveTheirOwnAttempts()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingLoginStore(databaseContext, clock);
        var first = NewTokenHash();
        var second = NewTokenHash();
        await store.SaveAsync(first, account.Id, Fingerprint);
        await store.SaveAsync(second, account.Id, Fingerprint);

        await store.TryCountCodeAttemptAsync(first);
        await store.TryCountCodeAttemptAsync(first);

        Assert.Equal(1, (await store.TryCountCodeAttemptAsync(second))!.TriedCodeCount);
    }

    // SS §6 : 40 requêtes simultanées, chacune avec son propre accès à la base comme sur deux instances, ne testent jamais plus de
    // 5 codes.
    [Fact]
    public async Task SimultaneousAttemptsFromSeveralInstancesNeverTestMoreThanFiveCodes()
    {
        var accountId = await SaveCommittedAccountAsync();
        var tokenHash = NewTokenHash();

        try
        {
            await using (var databaseContext = CreateDatabaseContext())
            {
                await new DatabaseWaitingLoginStore(databaseContext, clock).SaveAsync(tokenHash, accountId, Fingerprint);
            }

            var attempts = await Task.WhenAll(Enumerable.Range(1, 40).Select(async _ =>
            {
                await using var databaseContext = CreateDatabaseContext();
                return await new DatabaseWaitingLoginStore(databaseContext, clock).TryCountCodeAttemptAsync(tokenHash);
            }));

            var counted = attempts.Where(attempt => attempt != null).Select(attempt => attempt!.TriedCodeCount).Order().ToList();
            Assert.Equal(FiveCodeNumbers, counted);
        }
        finally
        {
            await DeleteCommittedAccountAsync(accountId);
        }
    }

    // --- Secrets d'activation

    // GR Auth et SS §7 : le secret est gardé chiffré, jamais en clair, et rendu déchiffré.
    [Fact]
    public async Task SecretIsKeptEncryptedAndFoundAgain()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingSecretStore(databaseContext, new AesGcmTotpSecretProtector(TwoFactorTestTools.CreateEncryptionKey()), clock);

        await store.SaveAsync(account.Id, "JBSWY3DPEHPK3PXP");

        var saved = await databaseContext.WaitingSecrets.AsNoTracking().SingleAsync(row => row.UserId == account.Id);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", saved.EncryptedSecret, StringComparison.Ordinal);
        Assert.Equal("JBSWY3DPEHPK3PXP", await store.FindAsync(account.Id));
    }

    [Fact]
    public async Task NewSecretReplacesThePreviousOneAndBelongsToItsAccountOnly()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var other = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingSecretStore(databaseContext, new AesGcmTotpSecretProtector(TwoFactorTestTools.CreateEncryptionKey()), clock);

        await store.SaveAsync(account.Id, "PREMIERSECRET");
        await store.SaveAsync(account.Id, "SECONDSECRET");

        Assert.Equal("SECONDSECRET", await store.FindAsync(account.Id));
        Assert.Null(await store.FindAsync(other.Id));
    }

    // Le secret chiffré pour un compte ne se déchiffre pas pour un autre : une ligne recopiée ne sert à rien.
    [Fact]
    public async Task SecretCopiedToAnotherAccountIsNotGiven()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var other = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingSecretStore(databaseContext, new AesGcmTotpSecretProtector(TwoFactorTestTools.CreateEncryptionKey()), clock);
        await store.SaveAsync(account.Id, "SECRETDUCOMPTE");
        await store.SaveAsync(other.Id, "SECRETDELAUTRE");

        await databaseContext.Database.ExecuteSqlAsync(
            $"UPDATE secret_attente SET secret_chiffre_attente = (SELECT secret_chiffre_attente FROM secret_attente WHERE id_utilisateur = {account.Id}) WHERE id_utilisateur = {other.Id}");

        Assert.Null(await store.FindAsync(other.Id));
    }

    [Fact]
    public async Task SecretWaitsExactlyTenMinutesAndIsThenDeleted()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingSecretStore(databaseContext, new AesGcmTotpSecretProtector(TwoFactorTestTools.CreateEncryptionKey()), clock);
        await store.SaveAsync(account.Id, "JBSWY3DPEHPK3PXP");

        clock.Advance(TwoFactorAuthenticationRules.WaitingSecretLifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(await store.FindAsync(account.Id));
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(await store.FindAsync(account.Id));
        Assert.True(await store.DeleteExpiredAsync() >= 1);
        Assert.False(await databaseContext.WaitingSecrets.AnyAsync(row => row.UserId == account.Id));
    }

    [Fact]
    public async Task RemovedSecretIsNotFoundAndRemovingItTwiceIsHarmless()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseWaitingSecretStore(databaseContext, new AesGcmTotpSecretProtector(TwoFactorTestTools.CreateEncryptionKey()), clock);
        await store.SaveAsync(account.Id, "JBSWY3DPEHPK3PXP");

        await store.RemoveAsync(account.Id);
        await store.RemoveAsync(account.Id);

        Assert.Null(await store.FindAsync(account.Id));
    }

    // Un compte effacé emporte ce qu'il avait en attente.
    [Fact]
    public async Task DeletedAccountTakesItsWaitingRowsAway()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        await new DatabaseWaitingLoginStore(databaseContext, clock).SaveAsync(NewTokenHash(), account.Id, Fingerprint);
        await new DatabaseWaitingSecretStore(databaseContext, new AesGcmTotpSecretProtector(TwoFactorTestTools.CreateEncryptionKey()), clock)
            .SaveAsync(account.Id, "JBSWY3DPEHPK3PXP");
        await new DatabaseBankAuthorizationStore(databaseContext, clock)
            .SaveAsync(NewTokenHash(), new PendingBankAuthorization(account.Id, "Banque de test", null));

        await databaseContext.Users.Where(row => row.Id == account.Id).ExecuteDeleteAsync();

        Assert.False(await databaseContext.WaitingLogins.AnyAsync(row => row.UserId == account.Id));
        Assert.False(await databaseContext.WaitingSecrets.AnyAsync(row => row.UserId == account.Id));
        Assert.False(await databaseContext.PendingBankAuthorizations.AnyAsync(row => row.UserId == account.Id));
    }

    // --- Autorisations bancaires commencées

    // SS §7 : un state ne sert qu'une fois.
    [Fact]
    public async Task AuthorizationIsTakenOnlyOnce()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseBankAuthorizationStore(databaseContext, clock);
        var stateHash = NewTokenHash();
        Assert.True(await store.SaveAsync(stateHash, new PendingBankAuthorization(account.Id, "Banque de test", null)));

        var taken = await store.TryTakeAsync(stateHash, account.Id);

        Assert.Equal(new PendingBankAuthorization(account.Id, "Banque de test", null), taken);
        Assert.Null(await store.TryTakeAsync(stateHash, account.Id));
    }

    // SS §7 : le state d'un autre compte est refusé, et oublié : un lien piégé ne peut plus servir à son auteur.
    [Fact]
    public async Task AuthorizationOfAnotherUserIsRefusedAndForgotten()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var author = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var victim = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseBankAuthorizationStore(databaseContext, clock);
        var stateHash = NewTokenHash();
        await store.SaveAsync(stateHash, new PendingBankAuthorization(author.Id, "Banque de test", null));

        Assert.Null(await store.TryTakeAsync(stateHash, victim.Id));
        Assert.Null(await store.TryTakeAsync(stateHash, author.Id));
    }

    [Fact]
    public async Task AuthorizationExpiresAfterFifteenMinutes()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseBankAuthorizationStore(databaseContext, clock);
        var kept = NewTokenHash();
        var expired = NewTokenHash();
        await store.SaveAsync(kept, new PendingBankAuthorization(account.Id, "Banque de test", null));
        await store.SaveAsync(expired, new PendingBankAuthorization(account.Id, "Banque de test", null));

        clock.Advance(DatabaseBankAuthorizationStore.AuthorizationLifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(await store.TryTakeAsync(kept, account.Id));
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(await store.DeleteExpiredAsync() >= 1);
        Assert.Null(await store.TryTakeAsync(expired, account.Id));
    }

    // Un utilisateur ne peut pas remplir la base : sa plus ancienne autorisation part quand il en commence une sixième.
    [Fact]
    public async Task UserKeepsAtMostFivePendingAuthorizations()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var store = new DatabaseBankAuthorizationStore(databaseContext, clock);
        var states = Enumerable.Range(1, DatabaseBankAuthorizationStore.MaximumPendingPerUser + 1).Select(_ => NewTokenHash()).ToList();

        foreach (var state in states)
        {
            await store.SaveAsync(state, new PendingBankAuthorization(account.Id, "Banque de test", null));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(DatabaseBankAuthorizationStore.MaximumPendingPerUser, await databaseContext.PendingBankAuthorizations.CountAsync(row => row.UserId == account.Id));
        Assert.Null(await store.TryTakeAsync(states[0], account.Id));
        Assert.NotNull(await store.TryTakeAsync(states[^1], account.Id));
    }

    // Le renouvellement d'une connexion d'un autre utilisateur, ou d'une connexion qui n'existe plus, n'est jamais gardé.
    [Fact]
    public async Task RenewalOfAConnectionOfAnotherUserIsNotKept()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var owner = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var other = await SaveConfirmedAccountAsync(databaseContext, NewAddress());
        var connection = new BankConnection("session-de-test-" + Guid.NewGuid().ToString("N"), "Banque de test", clock.GetUtcNow().UtcDateTime.AddDays(90), owner.Id);
        databaseContext.BankConnections.Add(connection);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();
        var store = new DatabaseBankAuthorizationStore(databaseContext, clock);

        Assert.True(await store.SaveAsync(NewTokenHash(), new PendingBankAuthorization(owner.Id, "Banque de test", connection.Id)));
        Assert.False(await SaveRefusedAsync(databaseContext, store, new PendingBankAuthorization(other.Id, "Banque de test", connection.Id)));
        Assert.False(await SaveRefusedAsync(databaseContext, store, new PendingBankAuthorization(owner.Id, "Banque de test", Guid.NewGuid())));
        Assert.Equal(0, await databaseContext.PendingBankAuthorizations.CountAsync(row => row.UserId == other.Id));
    }

    // Garde une autorisation que la base doit refuser, dans un point de sauvegarde : le refus n'annule pas la transaction du test.
    private static async Task<bool> SaveRefusedAsync(
        WalletFlowDatabaseContext databaseContext, DatabaseBankAuthorizationStore store, PendingBankAuthorization authorization)
    {
        await databaseContext.Database.ExecuteSqlRawAsync("SAVEPOINT avant_refus");
        var saved = await store.SaveAsync(NewTokenHash(), authorization);
        await databaseContext.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT avant_refus");

        return saved;
    }

    // SS §7 : 20 retours de la banque simultanés avec le même state, sur des instances différentes : un seul le reprend.
    [Fact]
    public async Task SimultaneousReturnsFromSeveralInstancesTakeTheStateOnlyOnce()
    {
        var accountId = await SaveCommittedAccountAsync();
        var stateHash = NewTokenHash();

        try
        {
            await using (var databaseContext = CreateDatabaseContext())
            {
                await new DatabaseBankAuthorizationStore(databaseContext, clock).SaveAsync(stateHash, new PendingBankAuthorization(accountId, "Banque de test", null));
            }

            var taken = await Task.WhenAll(Enumerable.Range(1, 20).Select(async _ =>
            {
                await using var databaseContext = CreateDatabaseContext();
                return await new DatabaseBankAuthorizationStore(databaseContext, clock).TryTakeAsync(stateHash, accountId);
            }));

            Assert.Single(taken, authorization => authorization != null);
        }
        finally
        {
            await DeleteCommittedAccountAsync(accountId);
        }
    }
}
