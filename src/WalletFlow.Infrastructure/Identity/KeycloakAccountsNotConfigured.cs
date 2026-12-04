using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Infrastructure.Identity;

// Les comptes de Keycloak, tant que l'API n'a pas le secret de son client (sans Keycloak, ou en développement) : chaque action sur
// un compte lève KeycloakUnavailableException, et rien n'est fait chez Keycloak. Sans Keycloak, il n'y a aucune inscription à
// effacer ni à compter : la liste est vide et le compte vaut 0, pour que le ménage et les statistiques de l'administrateur marchent.
// Hors du développement, l'API refuse de démarrer avec un émetteur de jetons mais sans ce secret (voir KeycloakSettings).
public sealed class KeycloakAccountsNotConfigured : IKeycloakAccounts
{
    private const string Reason = "Keycloak n'est pas configuré : le secret du client de l'API manque.";

    // Refuse la lecture du compte.
    public Task<KeycloakAccount?> FindAsync(Guid keycloakSubject, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse la recherche par adresse.
    public Task<KeycloakAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse la déconnexion.
    public Task LogOutEverywhereAsync(Guid keycloakSubject, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse l'effacement.
    public Task DeleteAsync(Guid keycloakSubject, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse le déblocage.
    public Task UnlockAsync(Guid keycloakSubject, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse le retrait de la double authentification.
    public Task RemoveTwoFactorAsync(Guid keycloakSubject, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse la lecture des passkeys.
    public Task<List<KeycloakPasskey>> ListPasskeysAsync(Guid keycloakSubject, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse le retrait d'une passkey.
    public Task<bool> RemovePasskeyAsync(Guid keycloakSubject, Guid passkeyId, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Refuse la vérification du mot de passe.
    public Task<bool> IsPasswordRightAsync(string email, string password, CancellationToken cancellationToken = default) => throw new KeycloakUnavailableException(Reason);

    // Sans Keycloak, aucune inscription n'attend sa confirmation.
    public Task<List<Guid>> FindUnconfirmedCreatedBeforeAsync(DateTime limit, int maximum, CancellationToken cancellationToken = default) => Task.FromResult(new List<Guid>());

    // Sans Keycloak, aucune inscription n'attend sa confirmation.
    public Task<int> CountUnconfirmedAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

    // Sans Keycloak, aucun compte n'est à relire la nuit.
    public Task<List<KeycloakListedAccount>> ListAsync(int first, int maximum, CancellationToken cancellationToken = default) => Task.FromResult(new List<KeycloakListedAccount>());

    // Sans Keycloak, aucune connexion par code de secours n'est à signaler.
    public Task<List<KeycloakRecoveryCodeLogin>> FindRecoveryCodeLoginsAsync(DateTime since, CancellationToken cancellationToken = default) => Task.FromResult(new List<KeycloakRecoveryCodeLogin>());

    // Sans Keycloak, aucun compte n'y est bloqué.
    public Task<int> CountLockoutsSinceAsync(DateTime since, CancellationToken cancellationToken = default) => Task.FromResult(0);
}
