using Microsoft.Extensions.Configuration;
using WalletFlow.Api.Configuration;

namespace WalletFlow.Tests.Api;

// Vérifie la lecture des réglages de Keycloak (SS §3) : sans émetteur, les jetons sont refusés ; un émetteur mal écrit, ou en
// HTTP ailleurs que sur un Keycloak local de développement, empêche l'API de démarrer.
public class KeycloakSettingsTests
{
    // Sans émetteur, il n'y a pas de réglages : l'API refusera tout jeton.
    [Fact]
    public void MissingIssuerGivesNoSettings()
    {
        Assert.Null(KeycloakSettings.Read(CreateConfiguration(null), false));
        Assert.Null(KeycloakSettings.Read(CreateConfiguration("   "), true));
    }

    // Un émetteur en HTTPS donne l'audience et le client par défaut, et des métadonnées en HTTPS.
    [Fact]
    public void HttpsIssuerUsesTheDefaults()
    {
        var settings = KeycloakSettings.Read(CreateConfiguration("https://auth.exemple.fr/realms/walletflow", secret: "secret"), false);

        Assert.NotNull(settings);
        Assert.Equal(("https://auth.exemple.fr/realms/walletflow", true, "walletflow-api"), (settings.Issuer, settings.RequiresHttpsMetadata, settings.Audience));
        Assert.Equal(["walletflow-mobile"], settings.AllowedClients);
        Assert.Equal(("walletflow-serveur", "secret"), (settings.AdminClientId, settings.AdminClientSecret));
    }

    // Un Keycloak local en HTTP n'est accepté qu'en développement, et seulement sur cette machine.
    [Theory]
    [InlineData("http://localhost:8180/realms/walletflow", true, true)]
    [InlineData("http://127.0.0.1:8180/realms/walletflow", true, true)]
    [InlineData("http://localhost:8180/realms/walletflow", false, false)]
    [InlineData("http://auth.exemple.fr/realms/walletflow", true, false)]
    public void HttpIssuerIsOnlyForLocalDevelopment(string issuer, bool isDevelopment, bool isAccepted)
    {
        if (isAccepted)
        {
            Assert.False(KeycloakSettings.Read(CreateConfiguration(issuer), isDevelopment)!.RequiresHttpsMetadata);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => KeycloakSettings.Read(CreateConfiguration(issuer), isDevelopment));
        }
    }

    // Un émetteur qui ne pourrait jamais être égal au « iss » d'un jeton empêche l'API de démarrer.
    [Theory]
    [InlineData("https://auth.exemple.fr/realms/walletflow/")]
    [InlineData("auth.exemple.fr/realms/walletflow")]
    [InlineData("https://auth.exemple.fr/realms/walletflow?x=1")]
    [InlineData("https://utilisateur:secret@auth.exemple.fr/realms/walletflow")]
    [InlineData("ftp://auth.exemple.fr/realms/walletflow")]
    public void MalformedIssuerStopsTheApi(string issuer)
    {
        Assert.Throws<InvalidOperationException>(() => KeycloakSettings.Read(CreateConfiguration(issuer), true));
    }

    // L'audience et les clients se règlent ; une liste de clients vide empêche l'API de démarrer.
    [Fact]
    public void AudienceAndClientsCanBeChosen()
    {
        var settings = KeycloakSettings.Read(CreateConfiguration("https://auth.exemple.fr/realms/walletflow", "api-test", " mobile , web ", "secret"), false);

        Assert.Equal("api-test", settings!.Audience);
        Assert.Equal(["mobile", "web"], settings.AllowedClients);
        Assert.Throws<InvalidOperationException>(() => KeycloakSettings.Read(CreateConfiguration("https://auth.exemple.fr/realms/walletflow", null, " , ", "secret"), false));
    }

    // Sans le secret du client de l'API, seul le développement démarre : ailleurs, l'API ne pourrait ni effacer ni administrer
    // les comptes Keycloak.
    [Fact]
    public void AdminSecretIsRequiredOutsideDevelopment()
    {
        Assert.Throws<InvalidOperationException>(() => KeycloakSettings.Read(CreateConfiguration("https://auth.exemple.fr/realms/walletflow", secret: "  "), false));
        Assert.Null(KeycloakSettings.Read(CreateConfiguration("http://localhost:8180/realms/walletflow"), true)!.AdminClientSecret);
    }

    // Crée une configuration avec ces réglages de Keycloak.
    private static IConfiguration CreateConfiguration(string? issuer, string? audience = null, string? clients = null, string? secret = null)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [KeycloakSettings.IssuerSetting] = issuer,
                [KeycloakSettings.AudienceSetting] = audience,
                [KeycloakSettings.AllowedClientsSetting] = clients,
                [KeycloakSettings.AdminClientSecretSetting] = secret
            })
            .Build();
    }
}
