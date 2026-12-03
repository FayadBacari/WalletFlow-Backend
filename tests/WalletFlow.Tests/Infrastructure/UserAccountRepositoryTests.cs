using Microsoft.EntityFrameworkCore;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Persistence.Repositories;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie les profils Keycloak et leurs liens dans la vraie base PostgreSQL locale, avec l'utilisateur de l'API.
// Chaque test travaille dans une transaction annulée à la fin : la base reste vide.
public class UserAccountRepositoryTests
{
    private static readonly DateTime Now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    // Crée un nouveau profil Keycloak avec cette adresse, sans l'enregistrer.
    private static User CreateProfile(string emailAddress, Guid? keycloakSubject = null)
    {
        return new User(keycloakSubject ?? Guid.NewGuid(), emailAddress, new TermsAcceptance("2026-11-23", Now));
    }

    // Crée un lien du support de ce compte, avec une empreinte unique, sans l'enregistrer.
    private static EmailToken CreateLink(Guid userId)
    {
        var hash = Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()) + new string('0', 32);

        return new EmailToken(EmailTokenType.TwoFactorDeactivation, hash, Now.AddHours(24), userId);
    }

    // Enregistre un lien, puis oublie les objets gardés en mémoire.
    private static async Task<EmailToken> SaveLinkAsync(WalletFlowDatabaseContext databaseContext, Guid userId)
    {
        var link = CreateLink(userId);
        databaseContext.EmailTokens.Add(link);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();

        return link;
    }

    // Les empreintes des liens de ce compte gardés en base.
    private static async Task<List<string>> ReadLinkHashesAsync(WalletFlowDatabaseContext databaseContext, Guid userId)
    {
        return await databaseContext.EmailTokens
            .Where(row => row.UserId == userId)
            .Select(row => row.TokenHash)
            .ToListAsync();
    }

    // Le profil entre avec ses 8 catégories, son compte Keycloak, son acceptation des CGU, le rôle utilisateur et les alertes par
    // e-mail.
    [Fact]
    public async Task NewProfileIsReallySavedWithItsCategories()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var profile = CreateProfile("test-depot-enregistrement@exemple.test");

        repository.PrepareNewAccount(profile, DefaultCategories.CreateForUser(profile.Id));
        Assert.True(await TrySaveChangesAsync(databaseContext));
        databaseContext.ChangeTracker.Clear();

        var reloaded = await databaseContext.Users.SingleAsync(row => row.Id == profile.Id);
        Assert.Equal(
            ("test-depot-enregistrement@exemple.test", profile.KeycloakSubject, UserRole.User, NotificationChannel.Email, "2026-11-23", (DateTime?)Now),
            (reloaded.Email, reloaded.KeycloakSubject, reloaded.Role, reloaded.NotificationChannel, reloaded.TermsVersion, reloaded.TermsAcceptedAt));
        Assert.Equal(8, await databaseContext.Categories.CountAsync(row => row.UserId == profile.Id));
    }

    // Le rôle, le canal et le type du lien sont écrits avec les codes du dictionnaire de données (DD §11).
    [Fact]
    public async Task ListValuesAreStoredWithTheCodesOfTheDataDictionary()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var profile = await SaveProfileAsync(databaseContext, "test-depot-codes@exemple.test");
        await SaveLinkAsync(databaseContext, profile.Id);

        var codes = await databaseContext.Database
            .SqlQuery<string>($"""
                SELECT role_utilisateur || '/' || canal_notification || '/' || type_jeton AS "Value"
                FROM utilisateur JOIN jeton USING (id_utilisateur)
                WHERE id_utilisateur = {profile.Id}
                """)
            .SingleAsync();

        Assert.Equal("utilisateur/email/desactivation_double_auth", codes);
    }

    // Un profil n'est trouvé, par son compte Keycloak ou par son identifiant, qu'une fois enregistré.
    [Fact]
    public async Task ProfileIsFoundByItsKeycloakAccountOnlyAfterItHasBeenSaved()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var profile = CreateProfile("test-depot-recherche@exemple.test");

        Assert.Null(await repository.FindByKeycloakSubjectAsync(profile.KeycloakSubject));

        repository.PrepareNewAccount(profile, DefaultCategories.CreateForUser(profile.Id));
        Assert.True(await TrySaveChangesAsync(databaseContext));
        databaseContext.ChangeTracker.Clear();

        Assert.Equal(profile.Id, (await repository.FindByKeycloakSubjectAsync(profile.KeycloakSubject))?.Id);
        Assert.Equal("test-depot-recherche@exemple.test", (await repository.FindByIdAsync(profile.Id))?.Email);
        Assert.Null(await repository.FindByKeycloakSubjectAsync(Guid.NewGuid()));
        Assert.Null(await repository.FindByIdAsync(Guid.NewGuid()));
    }

    // Deux premières requêtes du même compte Keycloak créent son profil au même instant : la seconde bute sur l'unicité de
    // sujet_keycloak. C'est un conflit, sans erreur, et rien du second profil ne reste : ni le profil, ni ses catégories.
    [Fact]
    public async Task SecondProfileOfTheSameKeycloakAccountIsAConflictThatLeavesNothing()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var subject = Guid.NewGuid();
        var first = CreateProfile("test-depot-doublon@exemple.test", subject);
        var second = CreateProfile("test-depot-doublon@exemple.test", subject);

        repository.PrepareNewAccount(first, DefaultCategories.CreateForUser(first.Id));
        var firstSaved = await TrySaveChangesAsync(databaseContext);
        repository.PrepareNewAccount(second, DefaultCategories.CreateForUser(second.Id));
        var secondSaved = await TrySaveChangesAsync(databaseContext);

        Assert.Equal((true, false), (firstSaved, secondSaved));
        Assert.Empty(databaseContext.ChangeTracker.Entries());
        Assert.Equal(first.Id, (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).Id);
        Assert.Equal(0, await databaseContext.Categories.CountAsync(row => row.UserId == second.Id));
    }

    // D9 : la copie de l'adresse n'est pas unique. Pendant qu'une adresse passe d'un compte Keycloak à l'autre, deux profils
    // peuvent la porter ; chacun garde sa copie, lue d'une seule lecture.
    [Fact]
    public async Task TwoProfilesMayCarryTheSameCopyOfAnAddress()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var first = await SaveProfileAsync(databaseContext, "test-depot-meme-adresse@exemple.test");
        var second = await SaveProfileAsync(databaseContext, "test-depot-meme-adresse@exemple.test");

        var copies = await repository.FindEmailCopiesAsync([first.KeycloakSubject, second.KeycloakSubject, Guid.NewGuid()]);

        Assert.Equal(
            new Dictionary<Guid, string>
            {
                [first.KeycloakSubject] = "test-depot-meme-adresse@exemple.test",
                [second.KeycloakSubject] = "test-depot-meme-adresse@exemple.test"
            },
            copies);
        Assert.Empty(databaseContext.ChangeTracker.Entries());
    }

    // Seule l'unicité qu'une autre requête peut prendre est un conflit : une adresse que la base refuse
    // (ck_utilisateur_email, en majuscules) reste une panne.
    [Fact]
    public async Task RefusedAddressIsNotMistakenForAConflict()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var profile = new User { Email = "Test-Depot-Majuscules@Exemple.test", KeycloakSubject = Guid.NewGuid() };

        repository.PrepareNewAccount(profile, DefaultCategories.CreateForUser(profile.Id));

        await Assert.ThrowsAsync<DbUpdateException>(() => TrySaveChangesAsync(databaseContext));
    }

    // Un nouveau lien remplace l'ancien lien du même compte, qui ne marche plus (SS §2) ; le lien d'un autre compte reste.
    [Fact]
    public async Task NewLinkReplacesOnlyTheOldLinkOfTheSameAccount()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var account = await SaveProfileAsync(databaseContext, "test-depot-lien@exemple.test");
        var other = await SaveProfileAsync(databaseContext, "test-depot-lien-autre@exemple.test");
        await SaveLinkAsync(databaseContext, account.Id);
        var otherLink = await SaveLinkAsync(databaseContext, other.Id);
        var newLink = CreateLink(account.Id);

        await repository.ReplaceTokenAsync(newLink);

        Assert.Equal([newLink.TokenHash], await ReadLinkHashesAsync(databaseContext, account.Id));
        Assert.Equal([otherLink.TokenHash], await ReadLinkHashesAsync(databaseContext, other.Id));
    }

    // Le remplacement d'un lien s'écrit tout de suite : il refuse de partir avec des changements qui attendent l'unité de travail.
    [Fact]
    public async Task LinkReplacementRefusesToCarryPendingChanges()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var account = await SaveProfileAsync(databaseContext, "test-depot-lien-attente@exemple.test");
        var pending = CreateProfile("test-depot-en-attente@exemple.test");
        repository.PrepareNewAccount(pending, DefaultCategories.CreateForUser(pending.Id));

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.ReplaceTokenAsync(CreateLink(account.Id)));

        Assert.Empty(await ReadLinkHashesAsync(databaseContext, account.Id));
    }

    // Un lien n'est trouvé que par son empreinte et son type.
    [Fact]
    public async Task LinkIsFoundOnlyByItsHash()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var account = await SaveProfileAsync(databaseContext, "test-depot-type-jeton@exemple.test");
        var link = await SaveLinkAsync(databaseContext, account.Id);

        Assert.Equal(account.Id, (await repository.FindTokenAsync(link.TokenHash, EmailTokenType.TwoFactorDeactivation))?.UserId);
        Assert.Null(await repository.FindTokenAsync(new string('f', 64), EmailTokenType.TwoFactorDeactivation));
    }

    // Les liens partis vers l'ancienne adresse ne partent qu'avec l'enregistrement, et seulement ceux de ce compte.
    [Fact]
    public async Task OldAddressLinksLeaveWithTheSaveAndOnlyForThisAccount()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var repository = new UserAccountRepository(databaseContext);
        var account = await SaveProfileAsync(databaseContext, "test-depot-ancienne-adresse@exemple.test");
        var other = await SaveProfileAsync(databaseContext, "test-depot-ancienne-adresse-autre@exemple.test");
        var link = await SaveLinkAsync(databaseContext, account.Id);
        var otherLink = await SaveLinkAsync(databaseContext, other.Id);

        await repository.PrepareOldAddressLinksRemovalAsync(account.Id);
        var beforeSave = await ReadLinkHashesAsync(databaseContext, account.Id);
        Assert.True(await TrySaveChangesAsync(databaseContext));

        Assert.Equal([link.TokenHash], beforeSave);
        Assert.Empty(await ReadLinkHashesAsync(databaseContext, account.Id));
        Assert.Equal([otherLink.TokenHash], await ReadLinkHashesAsync(databaseContext, other.Id));
    }

    // La recherche d'un jeton doit utiliser l'index unique de sa colonne : sinon, chaque clic sur un lien parcourt toute la table.
    [Fact]
    public async Task TokenSearchUsesTheUniqueIndexOfItsColumn()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();

        // Sur une table presque vide, PostgreSQL préfère lire toute la table : ce test le lui interdit.
        await databaseContext.Database.ExecuteSqlRawAsync("SET LOCAL enable_seqscan = off");

        var tokenHash = new string('a', 64);
        await using var command = databaseContext.EmailTokens
            .Where(row => row.TokenHash == tokenHash)
            .CreateDbCommand();
        command.CommandText = "EXPLAIN " + command.CommandText;

        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        Assert.Contains("jeton_empreinte_jeton_key", string.Join("\n", lines));
    }
}
