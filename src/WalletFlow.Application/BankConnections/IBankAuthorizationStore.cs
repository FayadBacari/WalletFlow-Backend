namespace WalletFlow.Application.BankConnections;

// Les autorisations commencées qui attendent le retour de la banque, 15 minutes au plus, 5 au plus par utilisateur (SS §7).
// Implémenté dans la couche Infrastructure, en base : le retour de la banque peut arriver sur une autre instance de l'API.
public interface IBankAuthorizationStore
{
    // Garde une autorisation commencée. Seule l'empreinte de son paramètre state sert à la retrouver. Renvoie faux si la connexion
    // à renouveler n'existe plus, ou n'est pas à cet utilisateur : rien n'est alors gardé.
    Task<bool> SaveAsync(string stateHash, PendingBankAuthorization authorization, CancellationToken cancellationToken = default);

    // Reprend l'autorisation de ce state, une seule fois, si elle n'a pas expiré et si elle appartient à cet utilisateur. Sinon
    // null. Le state présenté est oublié dans tous les cas : le state d'un autre compte, venu d'un lien piégé, ne peut plus servir
    // à l'auteur du lien.
    Task<PendingBankAuthorization?> TryTakeAsync(string stateHash, Guid userId, CancellationToken cancellationToken = default);

    // Efface les autorisations dont l'attente est finie, et renvoie leur nombre : la tâche de nettoyage s'en sert.
    Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default);
}
