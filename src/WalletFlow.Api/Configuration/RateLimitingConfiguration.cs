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
// connecté sur plusieurs appareils, ou qui change d'adresse IP, garde le même compteur.
public static class RateLimitingConfiguration
{
    public const string SignInMethodsPolicy = "moyens-de-connexion-par-adresse-ip";
    public const string CostlyReadPolicy = "lecture-couteuse-par-utilisateur";
    public const string VisitorSupportPolicy = "support-visiteur-par-adresse-ip";
    public const string TwoFactorSupportLinkPolicy = "lien-de-desactivation-de-la-double-auth-par-adresse-ip";
    public const string AccountDeletionPolicy = "suppression-du-compte-par-adresse-ip";
    public const string BankPolicy = "banque-par-utilisateur";
    public const string ProfileCreationPolicy = "creation-du-profil-par-adresse-ip";
    public const string InstallationPolicy = "installation-par-utilisateur";

    // Lien du support qui désactive la double authentification : 10 par heure et par adresse IP.
    public static readonly AttemptLimit TwoFactorSupportLinkLimit = new AttemptLimit(TwoFactorSupportLinkPolicy, 10, TimeSpan.FromHours(1));

    // Désactivation de la double authentification et retrait d'une passkey d'un compte Keycloak : 10 par heure et par adresse IP,
    // ensemble.
    public static readonly AttemptLimit SignInMethodsLimit = new AttemptLimit(SignInMethodsPolicy, 10, TimeSpan.FromHours(1));

    // Demande de suppression du compte : 10 par heure et par adresse IP.
    public static readonly AttemptLimit AccountDeletionLimit = new AttemptLimit(AccountDeletionPolicy, 10, TimeSpan.FromHours(1));

    // Recherche d'opérations, graphiques et liste des stratégies d'économies : 60 par minute et par utilisateur, toutes ces
    // routes ensemble. Chacune additionne beaucoup de lignes : sans limite, un seul compte pourrait charger la base en boucle.
    public static readonly AttemptLimit CostlyReadLimit = new AttemptLimit(CostlyReadPolicy, 60, TimeSpan.FromMinutes(1));

    // Formulaire de support des visiteurs : 3 demandes par heure et par adresse IP. Il est ouvert à tous : sans limite,
    // un script remplirait la base de demandes.
    public static readonly AttemptLimit VisitorSupportLimit = new AttemptLimit(VisitorSupportPolicy, 3, TimeSpan.FromHours(1));

    // Routes de la banque qui appellent le prestataire : la liste des banques, la connexion, son renouvellement, sa fin et la
    // déconnexion, 20 par heure et par utilisateur, toutes ensemble. Le prestataire limite les appels de toute l'application :
    // un seul compte ne doit pas pouvoir épuiser cette limite pour tous les autres.
    public static readonly AttemptLimit BankLimit = new AttemptLimit(BankPolicy, 20, TimeSpan.FromHours(1));

    // Création du profil d'un compte Keycloak : 30 par heure et par adresse IP. Le compte n'a pas encore de profil : la limite ne
    // peut pas compter par utilisateur. Une création n'arrive qu'une fois par compte, la suite rend le profil déjà créé ; la
    // limite reste large, car beaucoup de téléphones partagent la même adresse IP chez leur opérateur.
    public static readonly AttemptLimit ProfileCreationLimit = new AttemptLimit(ProfileCreationPolicy, 30, TimeSpan.FromHours(1));

    // Enregistrement de l'installation de l'application : 30 par heure et par utilisateur. L'application l'appelle à chaque
    // ouverture et après chaque connexion ; sans limite, un compte volé pourrait remplir sa liste d'appareils en boucle, et la
    // boîte mail de son propriétaire d'alertes.
    public static readonly AttemptLimit InstallationLimit = new AttemptLimit(InstallationPolicy, 30, TimeSpan.FromHours(1));

    // Chaque limite de route, par son nom, avec ce qu'elle compte : l'utilisateur connecté, ou l'adresse IP.
    private static readonly Dictionary<string, RouteLimit> RouteLimits = new List<RouteLimit>
    {
        new RouteLimit(SignInMethodsLimit, false),
        new RouteLimit(CostlyReadLimit, true),
        new RouteLimit(VisitorSupportLimit, false),
        new RouteLimit(TwoFactorSupportLinkLimit, false),
        new RouteLimit(AccountDeletionLimit, false),
        new RouteLimit(BankLimit, true),
        new RouteLimit(ProfileCreationLimit, false),
        new RouteLimit(InstallationLimit, true)
    }.ToDictionary(routeLimit => routeLimit.Limit.Name);

    // Les noms de toutes les limites de route : les tests vérifient que chaque route limitée en nomme une.
    public static IReadOnlyCollection<string> RouteLimitNames => RouteLimits.Keys;

    // Toutes les requêtes : 600 par minute et par adresse IP, dans une fenêtre glissante en 6 morceaux de 10 secondes : à cheval
    // sur deux minutes, un robot ne passe jamais le double. Une limite large, bien au-dessus d'un usage normal : elle arrête un robot
    // qui frappe partout, y compris les routes ouvertes à tous et les jetons inventés, qu'il faut vérifier avant de les refuser.
    // Chaque instance de l'API garde la sienne, en mémoire : elle passe avant toute lecture de la base.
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
    // IP. Sans jeton valable, la requête sera refusée plus loin (401) : elle compte avec son adresse IP.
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
