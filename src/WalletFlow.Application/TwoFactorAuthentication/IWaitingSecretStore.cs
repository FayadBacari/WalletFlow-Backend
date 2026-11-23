namespace WalletFlow.Application.TwoFactorAuthentication;

// Les secrets remis à l'utilisateur, qui attendent le premier code, 10 minutes au plus. Implémenté dans la couche Infrastructure,
// en base, chiffré comme le secret d'un compte activé (SS §2 et §7) : toutes les instances de l'API le voient.
public interface IWaitingSecretStore
{
    // Garde le secret de ce compte. Un nouveau secret remplace le précédent.
    Task SaveAsync(Guid accountId, string secret, CancellationToken cancellationToken = default);

    // Donne le secret de ce compte. Renvoie null s'il n'y en a pas, ou s'il a expiré.
    Task<string?> FindAsync(Guid accountId, CancellationToken cancellationToken = default);

    // Oublie le secret de ce compte. Ne fait rien s'il n'y en a plus.
    Task RemoveAsync(Guid accountId, CancellationToken cancellationToken = default);

    // Efface les secrets dont l'attente est finie, et renvoie leur nombre : la tâche de nettoyage s'en sert.
    Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default);
}
