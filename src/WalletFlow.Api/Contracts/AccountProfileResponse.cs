namespace WalletFlow.Api.Contracts;

// Réponse à la lecture du profil : ce que l'utilisateur connecté voit de son compte. Aucun secret n'en fait partie.
// IsTwoFactorEnabled est null pour un compte Keycloak quand Keycloak ne répond pas : l'état n'est pas connu.
public record AccountProfileResponse(string Email, string? LastName, string? FirstName, bool? IsTwoFactorEnabled);
