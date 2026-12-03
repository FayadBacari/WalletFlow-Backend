using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.Configuration;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace WalletFlow.Tests.EndToEnd;

// Fabrique des jetons comme ceux de Keycloak, signés par une clé RSA jetable de ce lancement des tests : aucun vrai Keycloak
// n'est appelé (stratégie §12). Chaque valeur se change pour fabriquer un jeton à refuser.
public static class KeycloakTestTokens
{
    public const string Issuer = "https://keycloak.test/realms/walletflow";
    public const string Audience = "walletflow-api";
    public const string Client = "walletflow-mobile";

    // La clé que l'API des tests connaît, et une autre qu'elle ne connaît pas.
    public static readonly RsaSecurityKey SigningKey = CreateKey("cle-des-tests");
    public static readonly RsaSecurityKey UnknownKey = CreateKey("cle-inconnue");

    // Règle l'API des tests pour qu'elle accepte ces jetons : l'émetteur des tests, réglé comme en production, et ses clés
    // publiques données d'avance, au lieu d'être lues chez Keycloak. Hors développement, l'API exige aussi le secret de son client
    // d'administration : la fabrique remplace ce client par un faux Keycloak.
    public static void AcceptIn(IWebHostBuilder builder)
    {
        builder.UseSetting(KeycloakSettings.IssuerSetting, Issuer);
        builder.UseSetting(KeycloakSettings.AdminClientSecretSetting, "secret-du-client-des-tests");
        builder.ConfigureTestServices(services =>
            services.PostConfigure<JwtBearerOptions>(WalletFlowAuthentication.KeycloakSchemeName, options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                configuration.SigningKeys.Add(SigningKey);
                options.Configuration = configuration;
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            }));
    }

    // Fabrique un jeton d'accès valable pour ce compte Keycloak ; change donne d'autres valeurs aux claims (null retire le claim).
    public static string Create(Guid subject, string email, Action<Dictionary<string, object?>>? change = null, RsaSecurityKey? key = null)
    {
        var claims = CreateClaims(subject, email);
        change?.Invoke(claims);
        var payload = JsonSerializer.Serialize(claims.Where(claim => claim.Value != null).ToDictionary(claim => claim.Key, claim => claim.Value));

        return new JsonWebTokenHandler().CreateToken(payload, new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.RsaSha256));
    }

    // Fabrique un jeton sans signature (« alg: none »), que tout serveur doit refuser.
    public static string CreateUnsigned(Guid subject, string email)
    {
        var header = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var payload = Base64UrlEncoder.Encode(JsonSerializer.Serialize(CreateClaims(subject, email)));

        return header + "." + payload + ".";
    }

    // Fabrique un jeton signé en HS256 avec la clé publique comme secret : l'attaque qui trompe un serveur mal réglé.
    public static string CreateSignedWithPublicKeyAsSecret(Guid subject, string email)
    {
        var publicKey = Encoding.UTF8.GetBytes(SigningKey.Rsa.ExportSubjectPublicKeyInfoPem());
        var payload = JsonSerializer.Serialize(CreateClaims(subject, email));

        return new JsonWebTokenHandler().CreateToken(payload, new SigningCredentials(new SymmetricSecurityKey(publicKey), SecurityAlgorithms.HmacSha256));
    }

    // Donne l'en-tête Authorization d'un jeton.
    public static AuthenticationHeaderValue AsHeader(string token)
    {
        return new AuthenticationHeaderValue("Bearer", token);
    }

    // Donne un moment en secondes depuis 1970, comme les claims de date des jetons.
    public static long ToSeconds(DateTimeOffset moment)
    {
        return moment.ToUnixTimeSeconds();
    }

    // Les claims d'un jeton d'accès de l'application mobile, comme Keycloak les écrit, valable 5 minutes.
    private static Dictionary<string, object?> CreateClaims(Guid subject, string email)
    {
        var now = DateTimeOffset.UtcNow;

        return new Dictionary<string, object?>
        {
            ["iss"] = Issuer,
            ["aud"] = Audience,
            ["azp"] = Client,
            ["typ"] = "Bearer",
            ["sub"] = subject.ToString(),
            ["iat"] = ToSeconds(now),
            ["nbf"] = ToSeconds(now),
            ["exp"] = ToSeconds(now.AddMinutes(5)),
            ["auth_time"] = ToSeconds(now.AddSeconds(-10)),
            ["email"] = email,
            ["email_verified"] = true
        };
    }

    // Crée une clé RSA de 2048 bits avec cet identifiant (« kid »).
    private static RsaSecurityKey CreateKey(string keyId)
    {
        return new RsaSecurityKey(RSA.Create(2048)) { KeyId = keyId };
    }
}
