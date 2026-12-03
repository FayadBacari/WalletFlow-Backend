namespace WalletFlow.Application.KeycloakProfiles;

// Résultat de la création du profil d'un compte Keycloak : toujours une seule des formes écrites dans ce fichier.
public abstract class KeycloakProfileCreationResult
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private KeycloakProfileCreationResult()
    {
    }

    // Le profil existe : il vient d'être créé, avec ses catégories par défaut, ou une requête précédente l'avait déjà créé.
    public sealed class Ready : KeycloakProfileCreationResult
    {
        public required Guid UserId { get; init; }
        public required bool IsNew { get; init; }
    }

    // La personne n'a pas accepté les CGU, ou n'a pas confirmé avoir au moins 18 ans : son espace n'est pas créé (GR Auth).
    public sealed class TermsRefused : KeycloakProfileCreationResult
    {
    }

    // Keycloak ne dit pas l'adresse confirmée : le compte n'est actif qu'après la confirmation (GR Auth).
    public sealed class EmailNotConfirmed : KeycloakProfileCreationResult
    {
    }

    // L'adresse du jeton manque, ou ne respecte pas les règles de l'API (DD §3) : elle ne peut pas être gardée.
    public sealed class EmailInvalid : KeycloakProfileCreationResult
    {
    }

    // Le compte n'existe plus chez Keycloak, bien que son jeton soit encore valable : il vient d'être effacé. Aucun profil vide
    // ne doit renaître après lui.
    public sealed class KeycloakAccountMissing : KeycloakProfileCreationResult
    {
    }

    // D'autres requêtes ont changé ces lignes à chaque passage : rien n'est créé.
    public sealed class NotSaved : KeycloakProfileCreationResult
    {
    }
}
