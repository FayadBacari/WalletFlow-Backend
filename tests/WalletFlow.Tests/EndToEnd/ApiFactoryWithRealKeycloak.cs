using Microsoft.AspNetCore.Hosting;
using WalletFlow.Api.Configuration;

namespace WalletFlow.Tests.EndToEnd;

// La vraie API sur la base de test, branchée sur un realm d'essai du vrai Keycloak local (voir RealKeycloakRealm) : ses clés
// publiques se lisent chez Keycloak, et son client d'administration lui parle pour de vrai. Elle tourne en développement, seul
// environnement où l'API accepte un Keycloak local en HTTP.
public class ApiFactoryWithRealKeycloak : ApiFactoryWithRealDatabase
{
    private readonly RealKeycloakRealm realm;

    // Garde le realm d'essai auquel brancher l'API.
    public ApiFactoryWithRealKeycloak(RealKeycloakRealm realm)
    {
        this.realm = realm;
    }

    // Ajoute les réglages du realm d'essai au branchement de la vraie API (nom imposé par le framework).
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Development");
        builder.UseSetting(KeycloakSettings.IssuerSetting, realm.Issuer);
        builder.UseSetting(KeycloakSettings.AllowedClientsSetting, RealKeycloakRealm.MobileClient);
        builder.UseSetting(KeycloakSettings.AdminClientSecretSetting, realm.ServerSecret);
    }
}
