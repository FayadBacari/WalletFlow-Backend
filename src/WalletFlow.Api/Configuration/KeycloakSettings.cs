namespace WalletFlow.Api.Configuration;

// Les réglages des jetons de Keycloak (SS §3) : l'émetteur exact des jetons, c'est-à-dire l'adresse du realm, l'audience qu'ils
// doivent viser, et les clients de Keycloak dont les jetons sont acceptés. Sans « Keycloak:Issuer », l'API refuse tout jeton :
// seules ses routes publiques répondent. Un émetteur mal écrit, ou en HTTP hors d'un Keycloak local de développement, empêche
// l'API de démarrer : les clés de signature voyageraient sans protection.
public sealed class KeycloakSettings
{
    public const string IssuerSetting = "Keycloak:Issuer";
    public const string AudienceSetting = "Keycloak:Audience";
    public const string AllowedClientsSetting = "Keycloak:AllowedClients";
    public const string AdminClientIdSetting = "Keycloak:AdminClientId";
    public const string AdminClientSecretSetting = "Keycloak:AdminClientSecret";
    public const string DefaultAdminClient = "walletflow-serveur";
    public const string DefaultAudience = "walletflow-api";
    public const string DefaultClient = "walletflow-mobile";

    // Reçoit des valeurs déjà vérifiées par Read.
    private KeycloakSettings(
        string issuer,
        bool requiresHttpsMetadata,
        string audience,
        IReadOnlyList<string> allowedClients,
        string adminClientId,
        string? adminClientSecret)
    {
        Issuer = issuer;
        RequiresHttpsMetadata = requiresHttpsMetadata;
        Audience = audience;
        AllowedClients = allowedClients;
        AdminClientId = adminClientId;
        AdminClientSecret = adminClientSecret;
    }

    // L'adresse du realm, comme Keycloak l'écrit dans « iss », par exemple https://auth.exemple.fr/realms/walletflow.
    public string Issuer { get; }

    // Faux seulement pour un Keycloak local de développement, en HTTP sur cette machine.
    public bool RequiresHttpsMetadata { get; }

    // La valeur que « aud » doit contenir : le jeton est fait pour cette API.
    public string Audience { get; }

    // Les clients de Keycloak (« azp ») dont les jetons sont acceptés : l'application mobile, et rien d'autre par défaut.
    public IReadOnlyList<string> AllowedClients { get; }

    // Le client confidentiel de l'API chez Keycloak, et son secret, qui vient des secrets, jamais du code ni de Git (SS §7).
    // Sans secret, l'API ne peut ni effacer, ni administrer les comptes Keycloak : seul le développement l'accepte.
    public string AdminClientId { get; }

    public string? AdminClientSecret { get; }

    // Lit les réglages. Renvoie null si l'émetteur n'est pas donné : l'API refuse alors tout jeton.
    public static KeycloakSettings? Read(IConfiguration configuration, bool isDevelopment)
    {
        var issuer = configuration[IssuerSetting]?.Trim();
        if (string.IsNullOrEmpty(issuer))
        {
            return null;
        }

        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var issuerAddress)
            || issuer.EndsWith('/')
            || !string.IsNullOrEmpty(issuerAddress.Query)
            || !string.IsNullOrEmpty(issuerAddress.Fragment)
            || !string.IsNullOrEmpty(issuerAddress.UserInfo))
        {
            throw new InvalidOperationException(
                "Le réglage « " + IssuerSetting + " » doit donner l'adresse du realm, sans « / » final, par exemple "
                + "https://auth.exemple.fr/realms/walletflow.");
        }

        var isLocalHttp = issuerAddress.Scheme == Uri.UriSchemeHttp && issuerAddress.IsLoopback;
        if (issuerAddress.Scheme != Uri.UriSchemeHttps && !(isDevelopment && isLocalHttp))
        {
            throw new InvalidOperationException(
                "Le réglage « " + IssuerSetting + " » doit être en HTTPS : seul un Keycloak local de développement peut être en HTTP.");
        }

        var audience = configuration[AudienceSetting]?.Trim();
        var allowedClients = (configuration[AllowedClientsSetting] ?? DefaultClient)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        if (allowedClients.Count == 0)
        {
            throw new InvalidOperationException("Le réglage « " + AllowedClientsSetting + " » doit nommer au moins un client de Keycloak.");
        }

        var adminClientId = configuration[AdminClientIdSetting]?.Trim();
        var adminClientSecret = configuration[AdminClientSecretSetting];
        if (string.IsNullOrWhiteSpace(adminClientSecret) && !isDevelopment)
        {
            throw new InvalidOperationException(
                "Le réglage « " + AdminClientSecretSetting + " » manque : sans lui, l'API ne peut ni effacer ni administrer les comptes "
                + "Keycloak (GR Suppression, GR Admin).");
        }

        return new KeycloakSettings(
            issuer,
            issuerAddress.Scheme == Uri.UriSchemeHttps,
            string.IsNullOrEmpty(audience) ? DefaultAudience : audience,
            allowedClients,
            string.IsNullOrEmpty(adminClientId) ? DefaultAdminClient : adminClientId,
            string.IsNullOrWhiteSpace(adminClientSecret) ? null : adminClientSecret);
    }
}
