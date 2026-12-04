using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using WalletFlow.Api.Contracts;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Api.Authentication;

// Les contrôles d'un jeton de Keycloak après sa signature (SS §3, stratégie §5.3) : un jeton d'accès, pas un jeton d'identité,
// d'un client permis, d'un compte Keycloak relié à son profil WalletFlow. L'identifiant du profil vient toujours de la base,
// jamais du jeton ni de la requête (SS §4).
public static class KeycloakTokenChecks
{
    // Le type qu'un jeton d'accès de Keycloak porte dans son claim « typ » ; un jeton d'identité porte « ID ».
    public const string AccessTokenType = "Bearer";
    public const string AuthenticationTimeClaim = "auth_time";

    private const string TypeClaim = "typ";
    private const string AuthorizedPartyClaim = "azp";
    private const string ReauthenticationRequiredItem = "WalletFlow.ReauthenticationRequired";
    private const string AccountBeingErasedItem = "WalletFlow.AccountBeingErased";

    // Tolérance d'horloge entre Keycloak et l'API, la même que pour l'expiration du jeton.
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    // Vérifie le jeton dont la signature, l'émetteur, l'audience et les dates viennent d'être acceptés, puis le relie à son
    // profil. Tout refus rend la requête anonyme : une route qui demande un utilisateur répond 401.
    public static async Task CheckAsync(TokenValidatedContext context, IReadOnlyList<string> allowedClients)
    {
        var user = context.Principal;
        if (user?.Identity is not ClaimsIdentity identity)
        {
            context.Fail("Le jeton ne donne aucune identité.");
            return;
        }

        if (user.FindFirstValue(TypeClaim) != AccessTokenType)
        {
            context.Fail("Ce n'est pas un jeton d'accès.");
            return;
        }

        var client = user.FindFirstValue(AuthorizedPartyClaim);
        if (client == null || !allowedClients.Contains(client))
        {
            context.Fail("Le jeton vient d'un client de Keycloak non permis.");
            return;
        }

        if (!Guid.TryParse(user.FindFirstValue(WalletFlowAuthentication.SubjectClaim), out var keycloakSubject)
            || keycloakSubject == Guid.Empty)
        {
            context.Fail("Le jeton ne donne pas l'identifiant du compte Keycloak.");
            return;
        }

        var clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
        var authenticatedAt = ReadAuthenticationTime(user);
        if (authenticatedAt == null || authenticatedAt > clock.GetUtcNow().UtcDateTime + ClockSkew)
        {
            context.Fail("Le jeton ne donne pas le moment de la connexion.");
            return;
        }

        var token = new KeycloakTokenFacts
        {
            Subject = keycloakSubject,
            AuthenticatedAt = authenticatedAt.Value,
            Email = user.FindFirstValue(WalletFlowAuthentication.EmailClaim),
            IsEmailConfirmed = user.FindFirstValue(WalletFlowAuthentication.EmailVerifiedClaim) == "true",
            InstallationId = ReadInstallationId(context.HttpContext.Request)
        };
        var accessService = context.HttpContext.RequestServices.GetRequiredService<KeycloakTokenAccessService>();
        var access = await accessService.CheckAsync(token, context.HttpContext.Connection.RemoteIpAddress, context.HttpContext.RequestAborted);

        if (access is KeycloakTokenAccess.Granted granted)
        {
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, granted.UserId.ToString()));
            if (granted.IsInstallationKnown)
            {
                identity.AddClaim(new Claim(WalletFlowAuthentication.KnownInstallationClaim, token.InstallationId.ToString()!));
            }
        }
        else if (access is KeycloakTokenAccess.ReauthenticationRequired)
        {
            context.HttpContext.Items[ReauthenticationRequiredItem] = true;
            context.Fail("La suppression du compte a été demandée après la connexion qui a donné ce jeton.");
        }
        else if (access is KeycloakTokenAccess.ErasureDue)
        {
            context.HttpContext.Items[AccountBeingErasedItem] = true;
            context.Fail("La suppression du compte est demandée depuis 30 jours : il attend son effacement.");
        }
    }

    // Donne l'identifiant d'installation de l'en-tête, ou null s'il manque, s'il est répété, illisible ou nul.
    public static Guid? ReadInstallationId(HttpRequest request)
    {
        var values = request.Headers[WalletFlowAuthentication.InstallationHeader];

        return values.Count == 1 && Guid.TryParseExact(values[0], "D", out var installationId) && installationId != Guid.Empty
            ? installationId
            : null;
    }

    // Donne le moment de la connexion qui a donné le jeton (« auth_time », en secondes depuis 1970), ou null s'il manque.
    public static DateTime? ReadAuthenticationTime(ClaimsPrincipal user)
    {
        var value = user.FindFirstValue(AuthenticationTimeClaim);
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds <= 0
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }

    // Répond 401 à une action sensible dont la connexion à Keycloak date de plus de 5 minutes, avec la clé
    // « reauthenticationRequired » : l'application relance la connexion de Keycloak, puis refait la demande.
    public static ObjectResult AnswerReauthenticationRequired(this ControllerBase controller)
    {
        return CreateReauthenticationAnswer(controller.HttpContext, controller.ProblemDetailsFactory);
    }

    // Donne la même réponse depuis un filtre, qui n'a pas de contrôleur.
    public static ObjectResult CreateReauthenticationAnswer(HttpContext httpContext, ProblemDetailsFactory problemDetailsFactory)
    {
        var errors = new ModelStateDictionary();
        errors.AddModelError(ErrorMessages.ReauthenticationRequiredKey, ErrorMessages.ReauthenticationRequired);
        var problem = problemDetailsFactory.CreateValidationProblemDetails(
            httpContext, errors, StatusCodes.Status401Unauthorized, WalletFlowAuthentication.LoginRequiredMessage);
        httpContext.Response.Headers.WWWAuthenticate = "Bearer";

        return new ObjectResult(problem) { StatusCode = StatusCodes.Status401Unauthorized };
    }

    // Répond 401 au format des autres erreurs, sans dire pourquoi le jeton est refusé. Deux exceptions : un jeton d'avant une
    // demande de suppression reçoit la clé « reauthenticationRequired », pour que l'application demande une nouvelle connexion ;
    // un jeton d'un compte dont la suppression est échue reçoit « accountBeingErased », car se reconnecter n'y changerait rien.
    public static async Task AnswerRefusalAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "Bearer";

        var problemContext = new ProblemDetailsContext { HttpContext = context.HttpContext };
        problemContext.ProblemDetails.Status = StatusCodes.Status401Unauthorized;
        problemContext.ProblemDetails.Title = WalletFlowAuthentication.LoginRequiredMessage;

        if (context.HttpContext.Items.ContainsKey(ReauthenticationRequiredItem))
        {
            problemContext.ProblemDetails.Extensions["errors"] = new Dictionary<string, string[]>
            {
                [ErrorMessages.ReauthenticationRequiredKey] = [ErrorMessages.ReauthenticationRequired]
            };
        }
        else if (context.HttpContext.Items.ContainsKey(AccountBeingErasedItem))
        {
            problemContext.ProblemDetails.Extensions["errors"] = new Dictionary<string, string[]>
            {
                [ErrorMessages.AccountBeingErasedKey] = [ErrorMessages.AccountBeingErased]
            };
        }

        var problemDetailsService = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetailsService.TryWriteAsync(problemContext);
    }
}
