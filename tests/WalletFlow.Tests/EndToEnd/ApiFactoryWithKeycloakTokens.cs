using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Configuration;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.EndToEnd;

// La vraie API sur la base de test, qui accepte les jetons de KeycloakTestTokens : l'émetteur des tests est réglé comme en
// production, et ses clés publiques sont données d'avance, au lieu d'être lues chez Keycloak. L'API d'administration de Keycloak
// est remplacée par un faux, que les tests lisent et peuvent mettre en panne.
public class ApiFactoryWithKeycloakTokens : ApiFactoryWithRealDatabase
{
    public FakeKeycloakAccounts Keycloak { get; } = new FakeKeycloakAccounts();

    // Ajoute les réglages de Keycloak au branchement de la vraie API (nom imposé par le framework).
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        KeycloakTestTokens.AcceptIn(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<IKeycloakAccounts>(Keycloak));
    }
}
