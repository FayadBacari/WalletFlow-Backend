namespace WalletFlow.Application.KeycloakProfiles;

// Les comptes chez Keycloak, par son API d'administration et le compte de service de l'API (stratégie §5.6 et §5.7).
// Implémenté dans la couche Infrastructure. Une panne de Keycloak, ou Keycloak non configuré, lève KeycloakUnavailableException :
// rien n'est alors fait chez Keycloak, et l'appelant décide de réessayer ou de refuser.
public interface IKeycloakAccounts
{
    // Lit l'état du compte : adresse confirmée, blocage, double authentification, date du mot de passe. Renvoie null s'il n'existe
    // plus.
    Task<KeycloakAccount?> FindAsync(Guid keycloakSubject, CancellationToken cancellationToken = default);

    // Cherche le compte qui utilise exactement cette adresse. Renvoie null s'il n'y en a pas.
    Task<KeycloakAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken = default);

    // Ferme toutes les sessions du compte chez Keycloak : ses jetons de rafraîchissement ne servent plus.
    Task LogOutEverywhereAsync(Guid keycloakSubject, CancellationToken cancellationToken = default);

    // Efface le compte chez Keycloak. Un compte déjà effacé ne change rien.
    Task DeleteAsync(Guid keycloakSubject, CancellationToken cancellationToken = default);

    // Lève le blocage du compte après trop d'essais (GR Admin).
    Task UnlockAsync(Guid keycloakSubject, CancellationToken cancellationToken = default);

    // Retire l'application d'authentification et les codes de secours du compte (GR Auth, lien du support).
    Task RemoveTwoFactorAsync(Guid keycloakSubject, CancellationToken cancellationToken = default);

    // Donne les passkeys du compte, de la plus ancienne à la plus récente (GR Auth). Un compte qui n'existe plus n'en a aucune.
    Task<List<KeycloakPasskey>> ListPasskeysAsync(Guid keycloakSubject, CancellationToken cancellationToken = default);

    // Retire cette passkey du compte (GR Auth). Renvoie faux si le compte n'a pas, ou plus, de passkey avec cet identifiant : un
    // autre moyen de connexion (mot de passe, application d'authentification, codes de secours) n'est jamais retiré par ici.
    Task<bool> RemovePasskeyAsync(Guid keycloakSubject, Guid passkeyId, CancellationToken cancellationToken = default);

    // Vérifie le seul mot de passe du compte, sans code, par le flux réservé au client de l'API. Chaque échec compte pour le blocage
    // chez Keycloak ; la session ouverte par un succès est aussitôt refermée.
    Task<bool> IsPasswordRightAsync(string email, string password, CancellationToken cancellationToken = default);

    // Donne au plus maximum comptes dont l'adresse n'est pas confirmée, créés avant limit (GR Auth : effacés après 24 heures).
    Task<List<Guid>> FindUnconfirmedCreatedBeforeAsync(DateTime limit, int maximum, CancellationToken cancellationToken = default);

    // Compte les inscriptions dont l'adresse n'est pas encore confirmée (statistiques de l'administrateur).
    Task<int> CountUnconfirmedAsync(CancellationToken cancellationToken = default);

    // Donne au plus maximum comptes à partir du rang first, pour le passage de nuit : copie des adresses (D9), inscriptions
    // abandonnées et profils sans compte (GR Auth). Moins de maximum comptes veut dire que la liste est finie. Un compte sans
    // adresse, comme un compte de service, a Email à null.
    Task<List<KeycloakListedAccount>> ListAsync(int first, int maximum, CancellationToken cancellationToken = default);

    // Donne les connexions faites avec un code de secours depuis cette date (GR Notifications), de la plus ancienne à la plus
    // récente. Keycloak les garde dans ses événements de connexion.
    Task<List<KeycloakRecoveryCodeLogin>> FindRecoveryCodeLoginsAsync(DateTime since, CancellationToken cancellationToken = default);

    // Compte les blocages après trop d'essais depuis cette date (statistiques de l'administrateur, GR Admin). Keycloak les garde
    // dans ses événements.
    Task<int> CountLockoutsSinceAsync(DateTime since, CancellationToken cancellationToken = default);
}

// Un compte de Keycloak tel que la liste des comptes le donne. Les dates sont en UTC.
public sealed class KeycloakListedAccount
{
    public required Guid Subject { get; init; }
    public required string? Email { get; init; }
    public required bool IsEmailConfirmed { get; init; }
    public required DateTime CreatedAt { get; init; }

    // Vrai si Keycloak attend encore que le compte choisisse son mot de passe : c'est le cas d'une inscription abandonnée après le
    // clic sur le lien de confirmation (GR Auth).
    public required bool IsAwaitingPassword { get; init; }
}

// Une passkey d'un compte : son identifiant chez Keycloak, son nom, s'il en a un, et sa date d'ajout, en UTC.
public sealed class KeycloakPasskey
{
    public required Guid Id { get; init; }
    public required string? Label { get; init; }
    public required DateTime CreatedAt { get; init; }
}

// Une connexion faite avec un code de secours : le compte et son moment, en UTC.
public sealed class KeycloakRecoveryCodeLogin
{
    public required Guid Subject { get; init; }
    public required DateTime At { get; init; }
}

// L'état d'un compte chez Keycloak, tel que l'administration le lit. Les dates sont en UTC.
public sealed class KeycloakAccount
{
    public required Guid Subject { get; init; }
    public required string? Email { get; init; }
    public required bool IsEmailConfirmed { get; init; }
    public required bool IsLocked { get; init; }
    // Vrai si le compte a l'application d'authentification : la connexion par mot de passe demande alors un code. Des codes de
    // secours restés seuls ne font rien demander.
    public required bool IsTwoFactorEnabled { get; init; }

    // La date d'ajout de l'application d'authentification, ou null si la double authentification n'est pas activée. Une
    // connexion plus ancienne ne l'a pas forcément utilisée (GR Admin).
    public required DateTime? TwoFactorEnabledAt { get; init; }

    // La date du mot de passe actuel, ou null si le compte n'en a pas encore choisi.
    public required DateTime? PasswordSetAt { get; init; }

    // Vrai si le compte a au moins un moyen de se connecter : mot de passe, passkey, application d'authentification ou codes.
    public required bool HasCredentials { get; init; }
    public required DateTime CreatedAt { get; init; }
}

// Keycloak ne répond pas, répond mal, ou n'est pas configuré : rien n'a été fait chez lui.
public sealed class KeycloakUnavailableException : Exception
{
    // Crée l'exception avec un message qui ne contient ni adresse ni secret.
    public KeycloakUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
