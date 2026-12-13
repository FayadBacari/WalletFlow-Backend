using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Émet des jetons au format de Keycloak, signés par une clé de test que l'API reconnaît,
// et des jetons hostiles pour les tests d'attaque (§13).
public sealed class EmetteurJetons
{
    public const string Emetteur = "https://keycloak.test/realms/walletflow";
    public const string Audience = "walletflow-api";
    public const string Client = "walletflow-mobile";

    public RsaSecurityKey Cle { get; } = new(RSA.Create(2048)) { KeyId = "cle-test" };

    // Jeton d'accès d'un utilisateur dont l'adresse est confirmée.
    public string Creer(
        string sub,
        string? email = null,
        bool emailVerifie = true,
        DateTimeOffset? authentifieLe = null,
        string audience = Audience,
        string emetteur = Emetteur,
        DateTime? expireLe = null,
        SecurityKey? cle = null,
        string algorithme = SecurityAlgorithms.RsaSha256,
        string? client = Client)
    {
        var maintenant = DateTime.UtcNow;
        var expiration = expireLe ?? maintenant.AddMinutes(5);
        var descripteur = new SecurityTokenDescriptor
        {
            Issuer = emetteur,
            Audience = audience,
            IssuedAt = expiration.AddMinutes(-5),
            NotBefore = expiration.AddMinutes(-5),
            Expires = expiration,
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", sub),
                new Claim("email", email ?? sub + "@exemple.fr"),
                new Claim("email_verified", emailVerifie ? "true" : "false", ClaimValueTypes.Boolean),
                new Claim("auth_time", (authentifieLe ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            ]),
            Claims = client is null ? null : new Dictionary<string, object> { ["azp"] = client },
            SigningCredentials = new SigningCredentials(cle ?? Cle, algorithme),
        };
        return new JsonWebTokenHandler().CreateToken(descripteur);
    }

    // Jeton sans signature (« alg: none »).
    public static string NonSigne(string sub)
    {
        static string Base64Url(string texte) => Base64UrlEncoder.Encode(texte);
        var maintenant = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var entete = Base64Url("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var corps = Base64Url($"{{\"iss\":\"{Emetteur}\",\"aud\":\"{Audience}\",\"sub\":\"{sub}\",\"email_verified\":true,\"exp\":{maintenant + 300},\"iat\":{maintenant}}}");
        return entete + "." + corps + ".";
    }
}
