using WalletFlow.Api.Configuration;
using WalletFlow.Api.Filters;
using WalletFlow.Application.Security;

namespace WalletFlow.Api.Middlewares;

// Applique la limite de débit de la route (SS §6). L'API le branche deux fois : avant la vérification du jeton pour les limites
// par adresse IP, qui refusent donc sans jamais vérifier le jeton ni lire son profil, et après pour les limites par utilisateur,
// qui lisent son identifiant. Chaque essai est compté en base, dans une fenêtre glissante, par le compteur que partagent toutes les instances de
// l'API (voir IAttemptCounter). Au-delà, la route répond 429, avec le moment exact où un essai se libère. L'essai compte même si
// le client raccroche : il ne peut pas dépasser la limite en abandonnant ses requêtes.
public sealed class RouteLimitMiddleware
{
    private readonly RequestDelegate next;
    private readonly TimeProvider clock;
    private readonly bool appliesUserLimits;

    // Reçoit la suite de l'API, l'horloge, et les limites que ce passage applique : celles par utilisateur, ou celles par adresse IP.
    public RouteLimitMiddleware(RequestDelegate next, TimeProvider clock, bool appliesUserLimits)
    {
        this.next = next;
        this.clock = clock;
        this.appliesUserLimits = appliesUserLimits;
    }

    // Compte l'essai de la route, s'il y a une limite, puis laisse passer la requête ou la refuse (nom imposé par ASP.NET Core).
    public async Task InvokeAsync(HttpContext context)
    {
        var routeLimitName = context.GetEndpoint()?.Metadata.GetMetadata<RouteLimitAttribute>()?.PolicyName;

        if (routeLimitName == null)
        {
            await next(context);
            return;
        }

        var routeLimit = RateLimitingConfiguration.FindRouteLimit(routeLimitName);

        if (routeLimit.CountsPerUser != appliesUserLimits)
        {
            await next(context);
            return;
        }

        var counter = context.RequestServices.GetRequiredService<IAttemptCounter>();
        var count = await counter.TryCountAsync(routeLimit.Limit, RateLimitingConfiguration.FindCountedKey(routeLimit, context), CancellationToken.None);

        if (count.IsAccepted)
        {
            await next(context);
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var freeAt = count.FreeAt ?? now + routeLimit.Limit.Window;
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = RetryDelays.InSeconds(freeAt - now);
    }
}
