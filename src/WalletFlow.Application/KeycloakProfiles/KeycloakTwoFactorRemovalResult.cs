namespace WalletFlow.Application.KeycloakProfiles;

// Résultat de la désactivation de la double authentification d'un compte Keycloak : toujours une seule des formes écrites dans ce
// fichier.
public abstract class KeycloakTwoFactorRemovalResult
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private KeycloakTwoFactorRemovalResult()
    {
    }

    // L'application d'authentification et les codes de secours sont retirés ; l'alerte part.
    public sealed class Removed : KeycloakTwoFactorRemovalResult
    {
    }

    // La connexion à Keycloak date de plus de 5 minutes : l'utilisateur doit d'abord se reconnecter.
    public sealed class ReauthenticationRequired : KeycloakTwoFactorRemovalResult
    {
    }

    // La double authentification n'était pas activée.
    public sealed class TwoFactorNotEnabled : KeycloakTwoFactorRemovalResult
    {
    }

    // Le compte n'existe plus, dans la base ou chez Keycloak.
    public sealed class AccountGone : KeycloakTwoFactorRemovalResult
    {
    }

    // D'autres requêtes ont changé le compte à chaque essai : l'alerte n'a pas pu être enregistrée.
    public sealed class NotSaved : KeycloakTwoFactorRemovalResult
    {
    }
}
