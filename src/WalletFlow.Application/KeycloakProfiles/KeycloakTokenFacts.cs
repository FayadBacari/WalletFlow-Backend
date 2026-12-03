namespace WalletFlow.Application.KeycloakProfiles;

// Ce que dit un jeton de Keycloak déjà vérifié, et l'installation de l'application qui l'envoie.
public sealed class KeycloakTokenFacts
{
    // L'identifiant du compte Keycloak (sub).
    public required Guid Subject { get; init; }

    // Le moment de la dernière vraie connexion (auth_time, en UTC), que le rafraîchissement du jeton ne change pas.
    public required DateTime AuthenticatedAt { get; init; }

    // L'adresse du compte chez Keycloak, et si Keycloak la dit confirmée.
    public required string? Email { get; init; }
    public required bool IsEmailConfirmed { get; init; }

    // L'identifiant de l'installation de l'application, lu dans l'en-tête de la requête, ou null s'il manque ou est illisible.
    public required Guid? InstallationId { get; init; }
}
