using WalletFlow.Api.Configuration;

namespace WalletFlow.Api.Middlewares;

// Sépare les points de santé du reste de l'API quand le réglage « HealthPort » est donné (SS §11) : sur ce port, seuls les points
// de santé répondent, et sur les autres, ils n'existent pas (404). Le proxy inverse ne publie que le port de l'API : l'état de la
// base et des tâches de fond ne se lit que depuis le réseau de l'hébergeur.
public sealed class HealthPortMiddleware
{
    private readonly RequestDelegate next;
    private readonly int healthPort;

    // Reçoit la suite de l'API et le port des points de santé.
    public HealthPortMiddleware(RequestDelegate next, int healthPort)
    {
        this.next = next;
        this.healthPort = healthPort;
    }

    // Laisse passer une requête qui vise le bon port, et répond 404 aux autres (nom imposé par ASP.NET Core).
    public async Task InvokeAsync(HttpContext context)
    {
        var isOnHealthPort = context.Connection.LocalPort == healthPort;
        var isHealthPath = context.Request.Path.StartsWithSegments(HealthConfiguration.PathPrefix, StringComparison.OrdinalIgnoreCase);

        if (isOnHealthPort != isHealthPath)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await next(context);
    }
}
