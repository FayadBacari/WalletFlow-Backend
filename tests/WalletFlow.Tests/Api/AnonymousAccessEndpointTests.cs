using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Authentication;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Application.BankConnections;
using WalletFlow.Application.Devices;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Notifications;
using WalletFlow.Application.Security;
using WalletFlow.Infrastructure.Emails;
using WalletFlow.Infrastructure.Persistence.Repositories;
using WalletFlow.Infrastructure.Persistence.Waiting;
using static WalletFlow.Tests.Api.ApiTestValues;

namespace WalletFlow.Tests.Api;

// Vérifie qu'une requête sans jeton de Keycloak n'atteint que les routes publiques déclarées (SS §4), avec un refus en
// français, et que l'API branche ses vrais accès à la base.
public class AnonymousAccessEndpointTests
{
    // Une route d'un utilisateur, sans jeton : 401 au format des erreurs, en français, avec les en-têtes de sécurité.
    [Fact]
    public async Task RouteOfLoggedInUserRefusesVisitorWithoutToken()
    {
        using var api = new ApiFactoryWithFakes();

        var response = await api.CreateClient().GetAsync("/api/account/profile");

        await AssertProblemTitleAsync(response, HttpStatusCode.Unauthorized, WalletFlowAuthentication.LoginRequiredMessage);
        SecurityHeadersAssertions.AssertExactSecurityHeaders(response);
    }

    // Le même refus en mode production.
    [Fact]
    public async Task ErrorWithoutTokenIsAlsoFrenchInProductionMode()
    {
        using var productionApi = new ApiFactoryInProduction();

        var response = await productionApi.CreateClient().GetAsync("/api/account/profile");

        await AssertProblemTitleAsync(response, HttpStatusCode.Unauthorized, WalletFlowAuthentication.LoginRequiredMessage);
    }

    // Un client qui refuse le JSON ne doit pas provoquer une erreur 500 : le code d'erreur reste juste.
    [Fact]
    public async Task ClientThatRefusesJsonStillGetsUnauthorized()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/html"));

        var response = await client.GetAsync("/api/account/profile");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Ajouter une route publique doit être un choix conscient : ce test oblige à la déclarer ici. Il n'en reste que deux : le
    // lien du support, ouvert depuis un e-mail, et le formulaire de support des visiteurs.
    [Fact]
    public void OnlyTheTwoExpectedRoutesCanBeCalledWithoutToken()
    {
        using var api = new ApiFactoryWithFakes();
        var routeProvider = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>();
        var publicRoutes = routeProvider.ActionDescriptors.Items
            .Where(route => route.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            .Select(route => route.AttributeRouteInfo!.Template!)
            .OrderBy(route => route, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["api/account/disable-two-factor", "api/support-requests/visitor"], publicRoutes);
    }

    // Les routes de l'ancienne authentification du site n'existent plus : Keycloak inscrit, connecte, récupère et débloque. Elles
    // répondent comme une adresse inconnue, avec ou sans jeton.
    [Theory]
    [InlineData("/api/account/register")]
    [InlineData("/api/account/confirm-email")]
    [InlineData("/api/account/login")]
    [InlineData("/api/account/login/two-factor")]
    [InlineData("/api/account/logout")]
    [InlineData("/api/account/forgot-password")]
    [InlineData("/api/account/reset-password")]
    [InlineData("/api/account/unlock")]
    [InlineData("/api/account/password")]
    [InlineData("/api/account/email")]
    [InlineData("/api/account/confirm-email-change")]
    [InlineData("/api/account/two-factor/start-activation")]
    [InlineData("/api/account/two-factor/finish-activation")]
    [InlineData("/api/account/two-factor/deactivate")]
    [InlineData("/api/account/csrf-token")]
    public async Task SiteAuthenticationRoutesNoLongerExist(string path)
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(path, new { email = Email, password = WrongPassword });

        await AssertProblemTitleAsync(response, HttpStatusCode.NotFound, "Cette adresse n'existe pas.");
    }

    // Les autres tests remplacent la base : celui-ci vérifie que l'API utilise bien les vrais accès à la base.
    [Fact]
    public void ApiUsesTheRealRepositoriesWhenNothingIsReplaced()
    {
        // La base indiquée n'est jamais contactée par ce test : les tâches de fond notent seulement leur panne dans le journal technique.
        using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(TestApiSettings.Apply);

        using var scope = api.Services.CreateScope();

        Assert.IsType<DeviceRepository>(scope.ServiceProvider.GetRequiredService<IDeviceRepository>());
        Assert.IsType<SecurityEventRepository>(scope.ServiceProvider.GetRequiredService<ISecurityEventRepository>());
        Assert.IsType<DatabaseBankAuthorizationStore>(scope.ServiceProvider.GetRequiredService<IBankAuthorizationStore>());
        Assert.IsType<DatabaseAttemptCounter>(scope.ServiceProvider.GetRequiredService<IAttemptCounter>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<DatabaseBackgroundTaskLocks>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<EmailRequestProcessingService>());
        Assert.IsType<EmailRequestRepository>(scope.ServiceProvider.GetRequiredService<IEmailRequestRepository>());
        Assert.IsType<FrenchSecurityAlertEmails>(scope.ServiceProvider.GetRequiredService<ISecurityAlertEmails>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<WaitingStateCleanupService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ForgottenDevicesCleanupService>());
    }
}
