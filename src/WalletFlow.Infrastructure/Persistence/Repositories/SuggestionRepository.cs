using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Suggestions;
using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence.Rows;

namespace WalletFlow.Infrastructure.Persistence.Repositories;

// Lit et écrit les stratégies d'économies (table suggestion) et leurs économies réalisées dans la base PostgreSQL. Chaque requête
// filtre sur l'utilisateur de la session (SS §4). Les objets lus ici sont suivis par EF Core, sauf mention contraire :
// l'unité de travail enregistre ce que leurs règles ont changé (voir IDatabaseUnitOfWork).
public class SuggestionRepository : ISuggestionRepository
{
    private readonly WalletFlowDatabaseContext databaseContext;
    private readonly UserLockCheck strategiesLock;

    // Reçoit l'accès à la base de la requête en cours, et prépare le contrôle du verrou des stratégies.
    public SuggestionRepository(WalletFlowDatabaseContext databaseContext)
    {
        this.databaseContext = databaseContext;
        strategiesLock = new UserLockCheck(databaseContext, UserLockRow.StrategiesDomain);
    }

    // Lit le verrou des stratégies de l'utilisateur (voir UserLockCheck).
    public async Task<bool> ReadStrategiesLockAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await strategiesLock.ReadAsync(userId, cancellationToken);
    }

    // Prépare l'écriture du verrou des stratégies lu, avec sa version (voir UserLockCheck).
    public void PrepareStrategiesLockCheck(Guid userId)
    {
        strategiesLock.Prepare(userId);
    }

    // Lit la ligne de l'utilisateur, suivie : le calcul du mois y note son mois.
    public async Task<User?> FindUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.Users.SingleOrDefaultAsync(user => user.Id == userId, cancellationToken);
    }

    // Donne toutes les stratégies de l'utilisateur. Elles passent par l'index ix_suggestion_utilisateur.
    public async Task<List<SavingsSuggestion>> FindAllAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.SavingsSuggestions
            .Where(suggestion => suggestion.UserId == userId)
            .ToListAsync(cancellationToken);
    }

    // Cherche la stratégie par son identifiant et par son utilisateur : celle d'un autre n'est jamais trouvée.
    public async Task<SavingsSuggestion?> FindAsync(Guid userId, Guid suggestionId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.SavingsSuggestions.SingleOrDefaultAsync(suggestion =>
            suggestion.Id == suggestionId
            && suggestion.UserId == userId,
            cancellationToken);
    }

    // Cherche les utilisateurs en SQL, par paquets, dans l'ordre de leur identifiant : un utilisateur dont le calcul échoue
    // ne bloque pas les suivants, puisque le paquet suivant commence après lui. Une opération existe dès qu'un compte d'une
    // de ses connexions en a une : chaque EXISTS s'arrête à la première ligne trouvée par l'index de sa table.
    public async Task<List<Guid>> FindUsersToCalculateAsync(DateOnly month, Guid? afterUserId, int count, CancellationToken cancellationToken = default)
    {
        var users = databaseContext.Users
            .AsNoTracking()
            .Where(user =>
                user.IsEmailConfirmed
                && user.DeletionRequestedAt == null
                && (user.LastSuggestionMonth == null || user.LastSuggestionMonth < month)
                && databaseContext.BankConnections.Any(connection =>
                    connection.UserId == user.Id
                    && databaseContext.BankAccounts.Any(account =>
                        account.BankConnectionId == connection.Id
                        && databaseContext.BankTransactions.Any(transaction => transaction.BankAccountId == account.Id))));

        if (afterUserId is Guid lastUserId)
        {
            users = users.Where(user => user.Id.CompareTo(lastUserId) > 0);
        }

        return await users
            .OrderBy(user => user.Id)
            .Select(user => user.Id)
            .Take(count)
            .ToListAsync(cancellationToken);
    }

    // Lit les économies des stratégies de l'utilisateur, sans les suivre. Ses stratégies sont lues d'abord : les économies sont
    // alors trouvées par la clé primaire (id_suggestion, mois_economie), sans parcourir celles des autres utilisateurs.
    public async Task<List<RealizedSaving>> FindRealizedSavingsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var suggestionIds = await FindAcceptedIdsAsync(userId, cancellationToken);

        return await databaseContext.RealizedSavings
            .AsNoTracking()
            .Where(saving => suggestionIds.Contains(saving.SuggestionId))
            .ToListAsync(cancellationToken);
    }

    // Additionne en SQL, en bigint, les économies des stratégies de l'utilisateur, trouvées comme dans FindRealizedSavingsAsync.
    public async Task<long> SumSavedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var suggestionIds = await FindAcceptedIdsAsync(userId, cancellationToken);

        return await databaseContext.RealizedSavings
            .Where(saving => suggestionIds.Contains(saving.SuggestionId))
            .SumAsync(saving => (long)saving.AmountInCents, cancellationToken);
    }

    // Efface en une seule instruction les stratégies ignorées à ce moment ou avant. Une stratégie ignorée n'a aucune économie
    // réalisée : seule une stratégie acceptée se mesure.
    public async Task<int> DeleteIgnoredBeforeAsync(DateTime ignoredBefore, CancellationToken cancellationToken = default)
    {
        return await databaseContext.SavingsSuggestions
            .Where(suggestion => suggestion.Status == SuggestionStatus.Ignored && suggestion.StatusChangedAt <= ignoredBefore)
            .ExecuteDeleteAsync(cancellationToken);
    }

    // Garde de côté la nouvelle stratégie : elle ne sera écrite qu'avec les autres changements.
    public void PrepareSuggestion(SavingsSuggestion suggestion)
    {
        databaseContext.SavingsSuggestions.Add(suggestion);
    }

    // Garde de côté l'économie mesurée : elle ne sera écrite qu'avec les autres changements. Deux calculs simultanés du même
    // mois butent sur la clé primaire : un conflit, et le passage suivant trouve le mois déjà noté.
    public void PrepareRealizedSaving(RealizedSaving saving)
    {
        databaseContext.RealizedSavings.Add(saving);
    }

    // Prépare l'effacement de la stratégie. Ses économies réalisées, s'il en avait, partiraient avec elle (ON DELETE CASCADE).
    public void PrepareDeletion(SavingsSuggestion suggestion)
    {
        databaseContext.SavingsSuggestions.Remove(suggestion);
    }

    // Lit les identifiants des stratégies acceptées de l'utilisateur, par l'index ix_suggestion_utilisateur : seules elles se
    // mesurent.
    private async Task<List<Guid>> FindAcceptedIdsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.SavingsSuggestions
            .Where(suggestion => suggestion.UserId == userId && suggestion.Status == SuggestionStatus.Accepted)
            .Select(suggestion => suggestion.Id)
            .ToListAsync(cancellationToken);
    }
}
