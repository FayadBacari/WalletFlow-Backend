using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.Users.Infrastructure.Keycloak;

namespace WalletFlow.Api.Socle;

// Réglages de sécurité HTTP (§3, §7).
public static class Securite
{
    // Validation des jetons Keycloak (serveur de ressources), autorisation par défaut, limitation de débit, CORS.
    public static IServiceCollection AjouterSecurite(this IServiceCollection services, IConfiguration configuration)
    {
        AjouterAuthentification(services, configuration);
        AjouterLimitesDebit(services);
        services.AddSingleton<JournalRefusDebit>();
        AjouterCorsEtProxy(services, configuration);
        return services;
    }

    // Jetons Keycloak : signature RS256, émetteur, audience, client émetteur, expiration, tolérance d'horloge de
    // 30 secondes (§3).
    private static void AjouterAuthentification(IServiceCollection services, IConfiguration configuration)
    {
        var keycloak = configuration.GetSection(OptionsKeycloak.Section).Get<OptionsKeycloak>() ?? new OptionsKeycloak();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.Authority = keycloak.Autorite;
                o.Audience = keycloak.Audience;
                o.RequireHttpsMetadata = keycloak.HttpsObligatoire;
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = "sub",
                };
                o.Events = new JwtBearerEvents { OnTokenValidated = contexte => VerifierClient(contexte, keycloak.ClientsAutorises) };
            });

        // Tout point d'entrée exige un jeton valide, sauf ceux marqués explicitement comme anonymes.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }

    // Refuse un jeton émis pour un client du realm qui n'est pas celui de l'application (revendication azp).
    private static Task VerifierClient(TokenValidatedContext contexte, IReadOnlyList<string> clients)
    {
        var client = contexte.Principal?.FindFirstValue("azp");
        if (client is null || !clients.Contains(client, StringComparer.Ordinal))
        {
            contexte.Fail("Jeton émis pour un autre client.");
        }

        return Task.CompletedTask;
    }

    // Limites de débit par utilisateur, plus strictes sur les opérations coûteuses (§7). La limite par adresse IP
    // ne vise que les appels sans jeton valide : derrière le NAT partagé d'un opérateur mobile, des milliers
    // d'utilisateurs connectés peuvent avoir la même adresse.
    private static void AjouterLimitesDebit(IServiceCollection services) =>
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(http => Callback(http)
                    ? RateLimitPartition.GetNoLimiter("callbacks")
                    : RateLimitPartition.GetTokenBucketLimiter(
                        CleUtilisateur(http),
                        _ => new TokenBucketRateLimiterOptions
                        {
                            TokenLimit = 120,
                            TokensPerPeriod = 60,
                            ReplenishmentPeriod = TimeSpan.FromSeconds(30),
                            QueueLimit = 0,
                        })),
                PartitionedRateLimiter.Create<HttpContext, string>(http => http.User.FindFirstValue("sub") is not null || Callback(http)
                    ? RateLimitPartition.GetNoLimiter("hors-anonymes")
                    : RateLimitPartition.GetTokenBucketLimiter(
                        CleAdresse(http),
                        _ => new TokenBucketRateLimiterOptions
                        {
                            TokenLimit = 300,
                            TokensPerPeriod = 150,
                            ReplenishmentPeriod = TimeSpan.FromSeconds(30),
                            QueueLimit = 0,
                        })));
            o.AddPolicy(LimitesDebit.Couteuse, http => RateLimitPartition.GetFixedWindowLimiter(
                CleUtilisateur(http) + "|" + PointEntree(http),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
            o.AddPolicy(LimitesDebit.Callbacks, http => RateLimitPartition.GetFixedWindowLimiter(
                CleAdresse(http),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 6000, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            o.OnRejected = (contexte, annulation) =>
                contexte.HttpContext.RequestServices.GetRequiredService<JournalRefusDebit>().NoterAsync(contexte.HttpContext, annulation);
        });

    // CORS limité au frontend ; adresses des mandataires de confiance pour l'adresse IP réelle.
    private static void AjouterCorsEtProxy(IServiceCollection services, IConfiguration configuration)
    {
        var origines = configuration.GetSection("Cors:Origines").Get<string[]>() ?? [];
        services.AddCors(o => o.AddDefaultPolicy(politique => politique
            .WithOrigins(origines)
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
            .WithHeaders("Authorization", "Content-Type")));

        var (adresses, reseaux) = Mandataires.Lire(configuration);
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
            foreach (var adresse in adresses)
            {
                o.KnownProxies.Add(adresse);
            }

            foreach (var reseau in reseaux)
            {
                o.KnownIPNetworks.Add(reseau);
            }
        });
    }

    // En-têtes de sécurité de chaque réponse (§7).
    public static IApplicationBuilder UtiliserEntetesSecurite(this IApplicationBuilder application) =>
        application.Use(async (http, suivant) =>
        {
            http.Response.OnStarting(() =>
            {
                var entetes = http.Response.Headers;
                entetes.XContentTypeOptions = "nosniff";
                entetes["Referrer-Policy"] = "no-referrer";
                entetes.XFrameOptions = "DENY";
                if (!http.Request.Path.StartsWithSegments("/scalar", StringComparison.Ordinal))
                {
                    entetes.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
                    entetes.CacheControl = "no-store";
                }

                return Task.CompletedTask;
            });
            await suivant(http);
        });

    // Clé de limitation : l'utilisateur du jeton, sinon l'adresse IP.
    private static string CleUtilisateur(HttpContext http) =>
        http.User.FindFirstValue("sub") is { } sub ? "u:" + sub : CleAdresse(http);

    // Clé de limitation par adresse IP.
    internal static string CleAdresse(HttpContext http) => "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "inconnue");

    // Vrai pour un callback de Salt Edge, soumis à sa propre limite.
    private static bool Callback(HttpContext http) =>
        http.Request.Path.StartsWithSegments(LimitesDebit.CheminCallbacks, StringComparison.Ordinal);

    // Point d'entrée visé : méthode et modèle de route, pour compter chaque opération coûteuse à part.
    private static string PointEntree(HttpContext http) =>
        http.Request.Method + " " + ((http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? http.Request.Path.Value);
}
