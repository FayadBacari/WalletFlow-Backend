using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using WalletFlow.Api.Configuration;

namespace WalletFlow.Api.Authentication;

// Reconnaît l'utilisateur de chaque requête par son jeton d'accès de Keycloak, dans l'en-tête Authorization (SS §3). L'API n'a
// ni cookie ni session : une requête sans jeton valable n'est reconnue par rien.
public static class WalletFlowAuthentication
{
    public const string KeycloakSchemeName = "JetonKeycloak";

    // Le refus d'une requête sans jeton valable, et d'une requête dont le compte n'existe plus.
    public const string LoginRequiredMessage = "Connecte-toi pour continuer.";

    // Les noms des claims lus dans un jeton de Keycloak, tels que Keycloak les écrit (MapInboundClaims est coupé).
    public const string SubjectClaim = "sub";
    public const string EmailClaim = "email";
    public const string EmailVerifiedClaim = "email_verified";

    // L'en-tête qui porte l'identifiant de l'installation de l'application mobile, sur chaque requête par jeton (stratégie §5.8).
    public const string InstallationHeader = "X-Installation-Id";

    // Le claim que l'API ajoute quand l'installation de la requête est enregistrée pour le compte (voir InstallationRequiredFilter).
    public const string KnownInstallationClaim = "walletflow_installation";

    // Ajoute la reconnaissance par jeton aux services de l'API.
    public static IServiceCollection AddWalletFlowAuthentication(this IServiceCollection services, KeycloakSettings? keycloakSettings)
    {
        services
            .AddAuthentication(KeycloakSchemeName)
            .AddJwtBearer(KeycloakSchemeName, options => ApplyTokenRules(options, keycloakSettings));

        return services;
    }

    // Règle la vérification des jetons (stratégie §5.3) : signature RS256 par une clé publiée par Keycloak, émetteur exact,
    // audience de l'API, expiration avec 30 secondes de tolérance, puis les contrôles de KeycloakTokenChecks. Sans réglages,
    // aucune clé ni aucun émetteur n'est connu : tout jeton est refusé, sans jamais appeler un serveur.
    private static void ApplyTokenRules(JwtBearerOptions options, KeycloakSettings? keycloakSettings)
    {
        options.MapInboundClaims = false;
        options.IncludeErrorDetails = false;
        options.SaveToken = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = keycloakSettings?.Issuer,
            ValidateAudience = true,
            ValidAudience = keycloakSettings?.Audience ?? KeycloakSettings.DefaultAudience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            AuthenticationType = KeycloakSchemeName,
            NameClaimType = SubjectClaim
        };

        if (keycloakSettings == null)
        {
            options.Configuration = new OpenIdConnectConfiguration();
        }
        else
        {
            options.Authority = keycloakSettings.Issuer;
            options.RequireHttpsMetadata = keycloakSettings.RequiresHttpsMetadata;
        }

        var allowedClients = keycloakSettings?.AllowedClients ?? [];
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context => KeycloakTokenChecks.CheckAsync(context, allowedClients),
            OnChallenge = KeycloakTokenChecks.AnswerRefusalAsync
        };
    }
}
