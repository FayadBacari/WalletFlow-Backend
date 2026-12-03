namespace WalletFlow.Application.AccountDeletion;

// Résultat d'une demande de suppression : toujours une seule des formes écrites dans ce fichier.
public abstract class AccountDeletionResult
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private AccountDeletionResult()
    {
    }

    // La suppression est demandée : le compte sera effacé à ce moment, sauf si l'utilisateur se reconnecte avant.
    public sealed class Requested : AccountDeletionResult
    {
        public required DateTime ErasesAt { get; init; }

        // Vrai si Keycloak n'a pas pu fermer les sessions du compte : ses jetons d'avant la demande restent refusés.
        public bool AreKeycloakSessionsLeftOpen { get; init; }
    }

    // La connexion à Keycloak date de plus de 5 minutes : l'utilisateur doit d'abord se reconnecter.
    public sealed class ReauthenticationRequired : AccountDeletionResult
    {
    }

    // Le compte n'existe plus.
    public sealed class AccountGone : AccountDeletionResult
    {
    }
}
