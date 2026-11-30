namespace WalletFlow.Application.TwoFactorAuthentication;

// Les connexions qui attendent leur code, 5 minutes au plus (SS §2). Implémenté dans la couche Infrastructure, en base : toutes les
// instances de l'API les voient, et un redémarrage ne les perd pas. Chaque écriture est immédiate.
public interface IWaitingLoginStore
{
    // Garde une nouvelle connexion en attente, avec l'empreinte du mot de passe vérifié (voir PasswordHashFingerprint). Seule
    // l'empreinte de son jeton sert à la retrouver.
    Task SaveAsync(string tokenHash, Guid accountId, string passwordFingerprint, CancellationToken cancellationToken = default);

    // Compte un essai de code de plus et donne la connexion, avant même de vérifier le code, en une seule écriture : des requêtes
    // simultanées, même sur deux instances, ne peuvent donc pas tester plus de 5 codes (SS §6).
    // Renvoie null si la connexion n'existe pas, si elle a expiré, ou si ses 5 essais sont déjà pris.
    Task<WaitingLogin?> TryCountCodeAttemptAsync(string tokenHash, CancellationToken cancellationToken = default);

    // Oublie une connexion en attente. Ne fait rien si elle n'existe plus.
    Task RemoveAsync(string tokenHash, CancellationToken cancellationToken = default);

    // Efface les connexions dont l'attente est finie, et renvoie leur nombre : la tâche de nettoyage s'en sert.
    Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default);
}
