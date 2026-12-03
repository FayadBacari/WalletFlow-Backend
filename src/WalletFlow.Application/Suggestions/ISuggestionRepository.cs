using WalletFlow.Domain.Suggestions;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Suggestions;

// Accès aux stratégies d'économies des utilisateurs (nom technique : suggestions) et à leurs économies réalisées. Implémenté
// dans la couche Infrastructure. Chaque recherche reçoit l'utilisateur de la requête : la stratégie d'un autre n'est jamais
// trouvée (SS §4). Les objets lus sont suivis, et les méthodes « Prepare… » n'écrivent rien (voir IDatabaseUnitOfWork).
public interface ISuggestionRepository
{
    // Lit le verrou des stratégies de l'utilisateur. Il doit être lu avant tout ce que les contrôles lisent (voir
    // PrepareStrategiesLockCheck). Renvoie faux si le compte n'existe plus.
    Task<bool> ReadStrategiesLockAsync(Guid userId, CancellationToken cancellationToken = default);

    // Le verrou des stratégies lu sera écrit avec les changements : l'enregistrement échoue alors si une autre écriture des
    // stratégies de cet utilisateur est passée depuis sa lecture. Les réponses à une stratégie et le calcul du mois d'un même
    // utilisateur passent ainsi un par un (SS §5) : deux réponses à la même stratégie n'en donnent qu'une. Les autres écritures de
    // l'utilisateur, comme une connexion, ne les gênent pas.
    void PrepareStrategiesLockCheck(Guid userId);

    // Lit la ligne de l'utilisateur et la suit, pour le calcul du mois qui y note son mois : changée, elle est écrite avec
    // la vérification de sa version. Renvoie null si le compte n'existe plus.
    Task<User?> FindUserAsync(Guid userId, CancellationToken cancellationToken = default);

    // Donne toutes les stratégies de l'utilisateur, de tous les mois et de tous les états, dans aucun ordre particulier.
    Task<List<SavingsSuggestion>> FindAllAsync(Guid userId, CancellationToken cancellationToken = default);

    // Cherche cette stratégie parmi celles de l'utilisateur. Renvoie null si elle n'existe pas, ou si elle est à un autre.
    Task<SavingsSuggestion?> FindAsync(Guid userId, Guid suggestionId, CancellationToken cancellationToken = default);

    // Donne, dans l'ordre de leur identifiant, au plus ce nombre d'utilisateurs après celui-ci (tous si null) dont ce mois
    // attend son calcul : compte confirmé et pas en suppression, au moins une opération, et un dernier mois calculé vide ou plus
    // ancien. Rien n'est suivi.
    Task<List<Guid>> FindUsersToCalculateAsync(DateOnly month, Guid? afterUserId, int count, CancellationToken cancellationToken = default);

    // Donne les économies déjà mesurées des stratégies de l'utilisateur. Rien n'est suivi.
    Task<List<RealizedSaving>> FindRealizedSavingsAsync(Guid userId, CancellationToken cancellationToken = default);

    // Additionne les économies réalisées des stratégies de l'utilisateur (DD §11, economies_realisees). Celles d'une stratégie
    // dont la catégorie a été supprimée restent comptées (GR Stratégies).
    Task<long> SumSavedAsync(Guid userId, CancellationToken cancellationToken = default);

    // Efface tout de suite, chez tous les utilisateurs, les stratégies ignorées à ce moment ou avant, et renvoie leur nombre :
    // leur pause de 30 jours est finie (DD §8).
    Task<int> DeleteIgnoredBeforeAsync(DateTime ignoredBefore, CancellationToken cancellationToken = default);

    // Garde de côté une nouvelle stratégie : elle ne sera enregistrée qu'avec les autres changements.
    void PrepareSuggestion(SavingsSuggestion suggestion);

    // Garde de côté une économie réalisée tout juste mesurée : elle ne sera enregistrée qu'avec les autres changements.
    void PrepareRealizedSaving(RealizedSaving saving);

    // Prépare l'effacement de cette stratégie, lue par FindAllAsync. Seule une stratégie sans réponse ou ignorée s'efface ainsi :
    // elle n'a aucune économie réalisée.
    void PrepareDeletion(SavingsSuggestion suggestion);
}
