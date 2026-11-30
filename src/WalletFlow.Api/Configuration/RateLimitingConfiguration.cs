using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Threading.RateLimiting;
using WalletFlow.Application.Security;

namespace WalletFlow.Api.Configuration;

// Limites de débit de l'API (SS §6). Au-delà de la limite, le serveur répond 429 « trop de requêtes », avec le délai après lequel
// réessayer. Toute requête compte d'abord dans la limite globale de son adresse IP, gardée en mémoire par chaque instance de
// l'API, avant toute lecture de la base. Puis une route limitée compte dans sa propre limite (voir RouteLimitMiddleware), gardée
// en base dans une fenêtre glissante : toutes les instances de l'API partagent ses compteurs, et un redémarrage ne les remet pas
// à zéro. Une limite de route compte par adresse IP, ou par utilisateur pour les routes réservées aux connectés : un utilisateur
// qui ouvre plusieurs sessions, ou change d'adresse IP, garde le même compteur.
public static class RateLimitingConfiguration
{
    public const string SignupPolicy = "inscription-par-adresse-ip";
    public const string ConfirmationPolicy = "confirmation-par-adresse-ip";
    public const string LoginPolicy = "connexion-par-adresse-ip";
    public const string PasswordRecoveryPolicy = "mot-de-passe-oublie-par-adresse-ip";
    public const string PasswordResetPolicy = "lien-de-recuperation-par-adresse-ip";
    public const string AccountUnlockPolicy = "lien-de-deblocage-par-adresse-ip";
    public const string TwoFactorCodePolicy = "code-de-double-authentification-par-adresse-ip";
    public const string TwoFactorSettingsPolicy = "reglage-de-la-double-authentification-par-adresse-ip";
    public const string PasswordChangePolicy = "changement-de-mot-de-passe-par-adresse-ip";
    public const string EmailChangePolicy = "changement-d-adresse-par-adresse-ip";
    public const string EmailChangeLinkPolicy = "lien-de-changement-d-adresse-par-adresse-ip";
    public const string CostlyReadPolicy = "lecture-couteuse-par-utilisateur";
    public const string VisitorSupportPolicy = "support-visiteur-par-adresse-ip";
    public const string TwoFactorSupportLinkPolicy = "lien-de-desactivation-de-la-double-auth-par-adresse-ip";
    public const string AccountDeletionPolicy = "suppression-du-compte-par-adresse-ip";
    public const string BankPolicy = "banque-par-utilisateur";

    // Connexion : 10 essais par minute et par adresse IP, en plus des 5 tentatives par compte.
    public static readonly AttemptLimit LoginLimit = new AttemptLimit(LoginPolicy, 10, TimeSpan.FromMinutes(1));

    // Inscription : 5 par heure et par adresse IP.
    public static readonly AttemptLimit SignupLimit = new AttemptLimit(SignupPolicy, 5, TimeSpan.FromHours(1));

    // Confirmation de l'inscription : 10 essais par heure et par adresse IP, en plus des 5 essais par lien.
    public static readonly AttemptLimit ConfirmationLimit = new AttemptLimit(ConfirmationPolicy, 10, TimeSpan.FromHours(1));

    // Mot de passe oublié, lien de récupération, lien de déblocage, lien de désactivation de la double authentification :
    // 10 par heure et par adresse IP. Chaque route a son compteur.
    public static readonly AttemptLimit PasswordRecoveryLimit = new AttemptLimit(PasswordRecoveryPolicy, 10, TimeSpan.FromHours(1));
    public static readonly AttemptLimit PasswordResetLimit = new AttemptLimit(PasswordResetPolicy, 10, TimeSpan.FromHours(1));
    public static readonly AttemptLimit AccountUnlockLimit = new AttemptLimit(AccountUnlockPolicy, 10, TimeSpan.FromHours(1));
    public static readonly AttemptLimit TwoFactorSupportLinkLimit = new AttemptLimit(TwoFactorSupportLinkPolicy, 10, TimeSpan.FromHours(1));

    // Code de double authentification : 10 essais par minute et par adresse IP, en plus des 5 essais par connexion.
    public static readonly AttemptLimit TwoFactorCodeLimit = new AttemptLimit(TwoFactorCodePolicy, 10, TimeSpan.FromMinutes(1));

    // Réglage de la double authentification : 10 par heure et par adresse IP, avec un seul compteur pour ses trois routes.
    public static readonly AttemptLimit TwoFactorSettingsLimit = new AttemptLimit(TwoFactorSettingsPolicy, 10, TimeSpan.FromHours(1));

    // Changement de mot de passe, et demande de suppression du compte : 10 par heure et par adresse IP, chacun son compteur.
    public static readonly AttemptLimit PasswordChangeLimit = new AttemptLimit(PasswordChangePolicy, 10, TimeSpan.FromHours(1));
    public static readonly AttemptLimit AccountDeletionLimit = new AttemptLimit(AccountDeletionPolicy, 10, TimeSpan.FromHours(1));

    // Changement d'adresse e-mail : 10 par heure et par adresse IP, en plus des 3 par heure et par nouvelle adresse.
    public static readonly AttemptLimit EmailChangeLimit = new AttemptLimit(EmailChangePolicy, 10, TimeSpan.FromHours(1));

    // Lien de changement d'adresse : 10 essais par heure et par adresse IP, en plus des 5 essais par lien.
    public static readonly AttemptLimit EmailChangeLinkLimit = new AttemptLimit(EmailChangeLinkPolicy, 10, TimeSpan.FromHours(1));

    // Recherche d'opérations, graphiques, liste des sacs et historique d'un sac : 60 par minute et par utilisateur, toutes ces
    // routes ensemble. Chacune additionne beaucoup de lignes : sans limite, un seul compte pourrait charger la base en boucle.
    public static readonly AttemptLimit CostlyReadLimit = new AttemptLimit(CostlyReadPolicy, 60, TimeSpan.FromMinutes(1));

    // Formulaire de support des visiteurs : 3 demandes par heure et par adresse IP. Il est ouvert à tous : sans limite,
    // un script remplirait la base de demandes.
    public static readonly AttemptLimit VisitorSupportLimit = new AttemptLimit(VisitorSupportPolicy, 3, TimeSpan.FromHours(1));

    // Routes de la banque qui appellent le prestataire : la liste des banques, la connexion, son renouvellement, sa fin et la
    // déconnexion, 20 par heure et par utilisateur, toutes ensemble. Le prestataire limite les appels de toute l'application :
    // un seul compte ne doit pas pouvoir épuiser cette limite pour tous les autres.
    public static readonly AttemptLimit BankLimit = new AttemptLimit(BankPolicy, 20, TimeSpan.FromHours(1));

    // Chaque limite de route, par son nom, avec ce qu'elle compte : l'utilisateur connecté, ou l'adresse IP.
    private static readonly Dictionary<string, RouteLimit> RouteLimits = new List<RouteLimit>
    {
        new RouteLimit(SignupLimit, false),
        new RouteLimit(ConfirmationLimit, false),
        new RouteLimit(LoginLimit, false),
        new RouteLimit(PasswordRecoveryLimit, false),
        new RouteLimit(PasswordResetLimit, false),
        new RouteLimit(AccountUnlockLimit, false),
        new RouteLimit(TwoFactorCodeLimit, false),
        new RouteLimit(TwoFactorSettingsLimit, false),
        new RouteLimit(PasswordChangeLimit, false),
        new RouteLimit(EmailChangeLimit, false),
        new RouteLimit(EmailChangeLinkLimit, false),
        new RouteLimit(CostlyReadLimit, true),
        new RouteLimit(VisitorSupportLimit, false),
        new RouteLimit(TwoFactorSupportLinkLimit, false),
        new RouteLimit(AccountDeletionLimit, false),
        new RouteLimit(BankLimit, true)
    }.ToDictionary(routeLimit => routeLimit.Limit.Name);

    // Les noms de toutes les limites de route : les tests vérifient que chaque route limitée en nomme une.
    public static IReadOnlyCollection<string> RouteLimitNames => RouteLimits.Keys;

    // Toutes les requêtes : 600 par minute et par adresse IP, dans une fenêtre glissante en 6 morceaux de 10 secondes : à cheval
    // sur deux minutes, un robot ne passe jamais le double. Une limite large, bien au-dessus d'un usage normal : elle arrête un robot
    // qui frappe partout, y compris les routes ouvertes à tous et les cookies de session inventés, que la base doit chercher avant
    // de les refuser. Chaque instance de l'API garde la sienne, en mémoire : elle passe avant toute lecture de la base.
    public static SlidingWindowRateLimiterOptions CreateGlobalLimit()
    {
        return new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 600,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6
        };
    }

    // Donne la limite de route de ce nom. Un nom inconnu est une faute dans le code : la requête tombe en panne, au lieu de passer
    // sans limite.
    public static RouteLimit FindRouteLimit(string policyName)
    {
        if (!RouteLimits.TryGetValue(policyName, out var routeLimit))
        {
            throw new InvalidOperationException("Aucune limite de route ne porte le nom « " + policyName + " ».");
        }

        return routeLimit;
    }

    // Donne ce que la limite compte pour cette requête : l'utilisateur connecté si elle compte par utilisateur, sinon l'adresse
    // IP. Sans session, la requête sera refusée plus loin (401) : elle compte avec son adresse IP.
    public static string FindCountedKey(RouteLimit routeLimit, HttpContext httpContext)
    {
        if (routeLimit.CountsPerUser && httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) is string userId)
        {
            return "utilisateur:" + userId;
        }

        return "adresse-ip:" + ReadIpAddress(httpContext);
    }

    // Ajoute la limite globale aux services de l'API. Les limites des routes passent par RouteLimitMiddleware.
    public static IServiceCollection AddWalletFlowRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Le refus dit quand réessayer : la fenêtre glissante ne donne pas son délai, et passé une fenêtre entière, la limite est
            // sûrement levée. Le corps de la réponse est écrit ensuite, au format de toutes les erreurs.
            options.OnRejected = (context, cancellationToken) =>
            {
                var delay = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var givenDelay) ? givenDelay : CreateGlobalLimit().Window;
                context.HttpContext.Response.Headers.RetryAfter = RetryDelays.InSeconds(delay);

                return ValueTask.CompletedTask;
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                RateLimitPartition.GetSlidingWindowLimiter(
                    ReadIpAddress(httpContext),
                    ipAddress => CreateGlobalLimit()));
        });

        return services;
    }

    // Donne l'adresse IP qui sert de compteur à une requête.
    private static string ReadIpAddress(HttpContext httpContext)
    {
        return FindCounterKey(httpContext.Connection.RemoteIpAddress);
    }

    // Donne le compteur d'une adresse IP. Une adresse IPv4 vue en IPv6 (::ffff:203.0.113.7) redevient une adresse IPv4 :
    // sinon, toutes les adresses IPv4 tomberaient dans le même bloc. Une adresse IPv6 compte pour tout son bloc /64 : un
    // abonné en reçoit un entier, et pourrait changer d'adresse à chaque requête pour échapper aux limites.
    public static string FindCounterKey(IPAddress? address)
    {
        if (address == null)
        {
            return "adresse-inconnue";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);

        return new IPAddress(bytes) + "/64";
    }

    // Une limite de route : ses essais, et si elle compte par utilisateur plutôt que par adresse IP.
    public sealed record RouteLimit(AttemptLimit Limit, bool CountsPerUser);
}
