namespace WalletFlow.Api.Filters;

// Donne à une route, ou à toutes les routes d'un contrôleur, sa limite de débit (voir RateLimitingConfiguration et
// RouteLimitMiddleware). Sur une route, elle remplace celle de son contrôleur.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class RouteLimitAttribute : Attribute
{
    // Reçoit le nom de la limite, une des constantes de RateLimitingConfiguration.
    public RouteLimitAttribute(string policyName)
    {
        PolicyName = policyName;
    }

    public string PolicyName { get; }
}
