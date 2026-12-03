using System.Net;
using System.Text.Json;
using WalletFlow.Api.Controllers;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.Api.KeycloakTokenLogin;

namespace WalletFlow.Tests.Api;

// Vérifie la route du téléchargement des données dans la vraie API, avec une fausse base et un jeton de Keycloak (GR Compte,
// SS §6) : une connexion à Keycloak de moins de 5 minutes, le nom du fichier, et 3 téléchargements par heure.
public class DataExportEndpointTests
{
    private const string ExportEndpoint = "/api/account/export";

    // Une connexion récente télécharge le fichier, sous son nom du jour, sans que rien ne le garde en cache.
    [Fact]
    public async Task RecentLoginDownloadsTheFile()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);
        api.ExportRepository.SaveDataFor(user.Account.Id, Email);

        var response = await user.Client.PostAsync(ExportEndpoint, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DataExportController.FileNamePrefix + "2026-11-04.json", response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var file = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(Email, file.GetProperty("profile").GetProperty("email").GetString());
    }

    // Une connexion de plus de 5 minutes ne lit rien : 401 avec la clé qui demande de se reconnecter.
    [Fact]
    public async Task OldLoginAsksToLogInAgain()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);
        api.ExportRepository.SaveDataFor(user.Account.Id, Email);
        api.Clock.Advance(TimeSpan.FromMinutes(6));

        var response = await user.Client.PostAsync(ExportEndpoint, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").TryGetProperty("reauthenticationRequired", out _));
        Assert.Empty(api.ExportRepository.ReadUserIds);
    }

    // SS §6 : le quatrième téléchargement de l'heure est refusé, avec le délai à attendre.
    [Fact]
    public async Task FourthTryInTheHourIsRefused()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);
        api.ExportRepository.SaveDataFor(user.Account.Id, Email);

        for (var tryNumber = 1; tryNumber <= 3; tryNumber++)
        {
            Assert.Equal(HttpStatusCode.OK, (await user.Client.PostAsync(ExportEndpoint, null)).StatusCode);
        }

        var fourth = await user.Client.PostAsync(ExportEndpoint, null);

        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.NotNull(fourth.Headers.RetryAfter);
    }
}
