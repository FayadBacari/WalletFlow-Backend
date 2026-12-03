using System.Net;
using System.Text.Json;
using WalletFlow.Api.Controllers;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.Api.KeycloakTokenLogin;

namespace WalletFlow.Tests.Api;

// Vérifie la route de la demande de suppression dans la vraie API, avec une fausse base et un jeton de Keycloak (GR Suppression,
// SS §2) : une connexion à Keycloak de moins de 5 minutes, le jour d'effacement à l'heure de Paris, et la limite par adresse IP.
public class AccountDeletionEndpointTests
{
    private const string DeletionEndpoint = "/api/account/delete";

    // Lit le corps JSON d'une réponse réussie.
    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    // Une connexion récente demande la suppression : le message, le jour d'effacement, et les sessions Keycloak fermées.
    [Fact]
    public async Task RecentLoginRequestsTheDeletionAndClosesKeycloakSessions()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);

        var answer = await ReadJsonAsync(await user.Client.PostAsync(DeletionEndpoint, null));

        Assert.Equal(AccountDeletionController.DeletionRequestedMessage, answer.GetProperty("message").GetString());
        Assert.Equal("2026-12-04", answer.GetProperty("erasureDate").GetString());
        Assert.NotNull(user.Account.DeletionRequestedAt);
        Assert.Equal([user.Subject], api.Keycloak.LoggedOut.ToList());
    }

    // Le jour d'effacement est celui de Paris : à 23 h 30 UTC, il est déjà le lendemain à Paris.
    [Fact]
    public async Task ErasureDayIsTheDayOfParis()
    {
        using var api = new ApiFactoryWithFakes();
        api.Clock.Advance(TimeSpan.FromHours(11.5));
        var user = LogInWithToken(api);

        var answer = await ReadJsonAsync(await user.Client.PostAsync(DeletionEndpoint, null));

        Assert.Equal(new DateTimeOffset(2026, 11, 4, 23, 30, 0, TimeSpan.Zero), api.Clock.GetUtcNow());
        Assert.Equal("2026-12-05", answer.GetProperty("erasureDate").GetString());
    }

    // Une connexion de plus de 5 minutes ne demande rien : 401 avec la clé qui demande de se reconnecter.
    [Fact]
    public async Task OldLoginAsksToLogInAgain()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);
        api.Clock.Advance(TimeSpan.FromMinutes(6));

        var response = await user.Client.PostAsync(DeletionEndpoint, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").TryGetProperty("reauthenticationRequired", out _));
        Assert.Null(user.Account.DeletionRequestedAt);
    }

    // SS §6 : 10 demandes par heure et par adresse IP ; la onzième est refusée, même d'un autre compte.
    [Fact]
    public async Task EleventhRequestFromTheSameAddressIsRefused()
    {
        using var api = new ApiFactoryWithFakes();
        for (var requestNumber = 1; requestNumber <= 10; requestNumber++)
        {
            var user = LogInWithToken(api, "compte-" + requestNumber + "@exemple.test");
            Assert.Equal(HttpStatusCode.OK, (await user.Client.PostAsync(DeletionEndpoint, null)).StatusCode);
        }

        var eleventh = await LogInWithToken(api, "compte-11@exemple.test").Client.PostAsync(DeletionEndpoint, null);

        Assert.Equal(HttpStatusCode.TooManyRequests, eleventh.StatusCode);
    }
}
