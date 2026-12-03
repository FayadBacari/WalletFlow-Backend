using System.Security.Claims;

namespace WalletFlow.Api.Authentication;

// Lit l'identifiant du profil que KeycloakTokenChecks a donné à la requête, une fois son jeton Keycloak relié à son profil.
public static class ProfileClaims
{
    // Donne l'identifiant du profil de l'utilisateur connecté. Il vient toujours du jeton vérifié, jamais de la requête (SS §4).
    public static Guid ReadUserId(ClaimsPrincipal user)
    {
        var claimValue = user.FindFirstValue(ClaimTypes.NameIdentifier);

        // KeycloakTokenChecks écrit toujours cet identifiant pour un jeton relié à son profil : sans lui, ProfileRequiredFilter
        // aurait refusé la requête.
        if (claimValue == null)
        {
            throw new InvalidOperationException("Le jeton ne donne pas l'identifiant de son profil.");
        }

        return Guid.Parse(claimValue);
    }
}
