namespace WalletFlow.Application.KeycloakProfiles;

// Résultat du retrait d'une passkey d'un compte Keycloak : toujours une seule des formes écrites dans ce fichier.
public abstract class KeycloakPasskeyRemovalResult
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private KeycloakPasskeyRemovalResult()
    {
    }

    // La passkey est retirée, et le journal le note.
    public sealed class Removed : KeycloakPasskeyRemovalResult
    {
    }

    // La connexion à Keycloak date de plus de 5 minutes : l'utilisateur doit d'abord se reconnecter.
    public sealed class ReauthenticationRequired : KeycloakPasskeyRemovalResult
    {
    }

    // Le compte n'a pas, ou plus, de passkey avec cet identifiant.
    public sealed class NotFound : KeycloakPasskeyRemovalResult
    {
    }

    // Le compte n'existe plus dans la base.
    public sealed class AccountGone : KeycloakPasskeyRemovalResult
    {
    }
}
