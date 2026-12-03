using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Infrastructure.Persistence.Repositories;

// Lit et écrit les comptes des utilisateurs et leurs liens dans la base PostgreSQL.
// Les objets lus ici sont suivis par EF Core : l'unité de travail enregistre ce que leurs règles ont changé (voir IDatabaseUnitOfWork).
public class UserAccountRepository : IUserAccountRepository
{
    private readonly WalletFlowDatabaseContext databaseContext;

    // Reçoit l'accès à la base de la requête en cours.
    public UserAccountRepository(WalletFlowDatabaseContext databaseContext)
    {
        this.databaseContext = databaseContext;
    }

    // Cherche le profil relié à ce compte Keycloak. Renvoie null s'il n'y en a pas encore.
    public async Task<User?> FindByKeycloakSubjectAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        return await databaseContext.Users.SingleOrDefaultAsync(user =>
            user.KeycloakSubject == keycloakSubject,
            cancellationToken);
    }

    // Donne l'adresse copiée dans le profil de chacun de ces comptes Keycloak, en une lecture, sans suivre les profils.
    public async Task<Dictionary<Guid, string>> FindEmailCopiesAsync(IReadOnlyCollection<Guid> keycloakSubjects, CancellationToken cancellationToken = default)
    {
        var copies = await databaseContext.Users.AsNoTracking()
            .Where(user => keycloakSubjects.Contains(user.KeycloakSubject))
            .Select(user => new { Subject = user.KeycloakSubject, user.Email })
            .ToListAsync(cancellationToken);

        return copies.ToDictionary(copy => copy.Subject, copy => copy.Email);
    }

    // Lit les profils Keycloak dont les CGU ont été acceptées avant cette date.
    public async Task<Dictionary<Guid, Guid>> FindKeycloakProfilesCreatedBeforeAsync(DateTime createdBefore, CancellationToken cancellationToken = default)
    {
        var profiles = await databaseContext.Users.AsNoTracking()
            .Where(user => user.TermsAcceptedAt != null && user.TermsAcceptedAt < createdBefore)
            .Select(user => new { Subject = user.KeycloakSubject, user.Id })
            .ToListAsync(cancellationToken);

        return profiles.ToDictionary(profile => profile.Subject, profile => profile.Id);
    }

    // Cherche un compte par son identifiant. Renvoie null s'il n'existe plus.
    public async Task<User?> FindByIdAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.Users.SingleOrDefaultAsync(user =>
            user.Id == accountId,
            cancellationToken);
    }

    // Cherche un jeton de ce type par son empreinte. Renvoie null s'il n'existe pas : un lien ne sert jamais à un autre usage.
    public async Task<EmailToken?> FindTokenAsync(string tokenHash, EmailTokenType tokenType, CancellationToken cancellationToken = default)
    {
        return await databaseContext.EmailTokens.SingleOrDefaultAsync(token =>
            token.TokenHash == tokenHash
            && token.Type == tokenType,
            cancellationToken);
    }

    // Efface l'ancien jeton du même type et du même compte, puis enregistre le nouveau : l'ancien lien ne marche plus (SS §2),
    // et il ne reste jamais qu'un jeton par type et par compte. L'effacement est direct : un clic sur l'ancien lien au même instant
    // ne peut pas le faire échouer. Les deux écritures forment une seule transaction SQL : si l'enregistrement du nouveau jeton
    // échoue, l'ancien n'est pas effacé, et le compte n'est jamais laissé sans lien. Cette écriture est immédiate :
    // elle refuse de partir si des changements attendent l'unité de travail, pour ne jamais les emporter avec elle.
    public async Task ReplaceTokenAsync(EmailToken newToken, CancellationToken cancellationToken = default)
    {
        databaseContext.ThrowIfChangesArePending();

        // Une transaction déjà ouverte par l'appelant couvre les deux écritures : EF Core refuse d'en ouvrir une seconde.
        if (databaseContext.Database.CurrentTransaction != null)
        {
            await DeleteOldThenAddTokenAsync(newToken, cancellationToken);
            return;
        }

        await using var transaction = await databaseContext.Database.BeginTransactionAsync(cancellationToken);
        await DeleteOldThenAddTokenAsync(newToken, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Efface l'ancien jeton du même type et du même compte, puis enregistre le nouveau, dans la transaction en cours.
    private async Task DeleteOldThenAddTokenAsync(EmailToken newToken, CancellationToken cancellationToken = default)
    {
        await databaseContext.EmailTokens
            .Where(token =>
                token.UserId == newToken.UserId
                && token.Type == newToken.Type)
            .ExecuteDeleteAsync(cancellationToken);

        databaseContext.EmailTokens.Add(newToken);

        await databaseContext.SaveChangesAsync(cancellationToken);
    }

    // Prépare l'ajout du nouveau profil et de ses catégories : l'unité de travail les enregistre avec le reste, ou rien (MPD §3).
    // Si une autre requête vient de créer le profil du même compte Keycloak, l'unicité de sujet_keycloak refuse l'enregistrement.
    public void PrepareNewAccount(User newAccount, List<Category> categories)
    {
        databaseContext.Users.Add(newAccount);
        databaseContext.Categories.AddRange(categories);
    }

    // Prépare l'effacement des liens du support qui désactivent la double authentification du compte : ils sont partis vers
    // l'ancienne adresse (SS §2).
    // EF Core suit ces liens : si l'un d'eux vient de servir ou d'être remplacé, l'enregistrement échoue et le passage recommence.
    public async Task PrepareOldAddressLinksRemovalAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var links = await databaseContext.EmailTokens
            .Where(token => token.UserId == accountId && token.Type == EmailTokenType.TwoFactorDeactivation)
            .ToListAsync(cancellationToken);

        databaseContext.EmailTokens.RemoveRange(links);
    }

    // Le compte sera écrit même si rien n'y a changé : cette écriture contrôle en base la version de la ligne,
    // et elle échoue si une autre requête a changé le compte depuis sa lecture. EF Core n'écrit une ligne que si une colonne
    // a changé : le canal des alertes est donc réécrit avec sa propre valeur.
    public void PrepareUnchangedCheck(User account)
    {
        databaseContext.Entry(account).Property(nameof(User.NotificationChannel)).IsModified = true;
    }

    // Prépare l'effacement de tous les liens du compte. EF Core les suit : si l'un d'eux vient de servir ou d'être remplacé,
    // l'enregistrement échoue et le passage recommence.
    public async Task PrepareAllLinksRemovalAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var links = await databaseContext.EmailTokens
            .Where(token => token.UserId == accountId)
            .ToListAsync(cancellationToken);

        databaseContext.EmailTokens.RemoveRange(links);
    }

    // Lit les comptes dont la suppression est demandée à cette date ou avant.
    public async Task<List<Guid>> FindAccountsToEraseAsync(DateTime requestedAtOrBefore, CancellationToken cancellationToken = default)
    {
        return await databaseContext.Users
            .AsNoTracking()
            .Where(user => user.DeletionRequestedAt != null && user.DeletionRequestedAt <= requestedAtOrBefore)
            .OrderBy(user => user.DeletionRequestedAt)
            .ThenBy(user => user.Id)
            .Select(user => user.Id)
            .ToListAsync(cancellationToken);
    }

    // EF Core efface la ligne du compte en vérifiant sa version (xmin) : une connexion qui vient d'annuler la suppression fait
    // échouer l'effacement. La base efface tout ce qui appartient au compte (ON DELETE CASCADE), et son déclencheur retire
    // l'identifiant et l'adresse IP de ses événements du journal.
    public void PrepareErasure(User account)
    {
        databaseContext.Users.Remove(account);
    }
}
