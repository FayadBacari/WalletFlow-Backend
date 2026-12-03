using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Contracts;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.Api.KeycloakTokenLogin;

namespace WalletFlow.Tests.Api;

// Vérifie les routes du profil et du nom dans la vraie API, avec une fausse base et un jeton de Keycloak (GR Compte).
public class AccountSettingsEndpointTests
{
    private const string ProfileEndpoint = "/api/account/profile";
    private const string NameEndpoint = "/api/account/name";

    // Lit le profil du client connecté.
    private static async Task<JsonElement> ReadProfileAsync(HttpClient client)
    {
        var response = await client.GetAsync(ProfileEndpoint);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    // Le profil donne l'adresse, le nom, le prénom et la double authentification lue chez Keycloak. Ce sont des données
    // personnelles : aucun navigateur ni intermédiaire ne doit les garder.
    [Fact]
    public async Task ProfileGivesTheDataOfTheConnectedAccountAndIsNeverCached()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);

        var response = await user.Client.GetAsync(ProfileEndpoint);
        var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Email, profile.GetProperty("email").GetString());
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("lastName").ValueKind);
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("firstName").ValueKind);
        Assert.False(profile.GetProperty("isTwoFactorEnabled").GetBoolean());
        Assert.Equal(4, profile.EnumerateObject().Count());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    // Le nom et le prénom sont gardés sous leur forme enregistrée, puis effacés par des champs vides.
    [Fact]
    public async Task NameIsSavedThenShownInTheProfileThenErased()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);

        var savedResponse = await user.Client.PostAsJsonAsync(NameEndpoint, new { lastName = " Dupont ", firstName = "Élise" });
        var savedProfile = await ReadProfileAsync(user.Client);
        var erasedResponse = await user.Client.PostAsJsonAsync(NameEndpoint, new { lastName = "", firstName = (string?)null });
        var erasedProfile = await ReadProfileAsync(user.Client);

        Assert.Equal(HttpStatusCode.OK, savedResponse.StatusCode);
        Assert.Equal("Dupont", savedProfile.GetProperty("lastName").GetString());
        Assert.Equal("Élise", savedProfile.GetProperty("firstName").GetString());
        Assert.Equal(HttpStatusCode.OK, erasedResponse.StatusCode);
        Assert.Equal(JsonValueKind.Null, erasedProfile.GetProperty("lastName").ValueKind);
        Assert.Equal(JsonValueKind.Null, erasedProfile.GetProperty("firstName").ValueKind);
    }

    // Chaque champ refusé garde sa propre clé, avec le message des règles.
    [Fact]
    public async Task InvalidNameFieldsAreRefusedOnTheirOwnKeys()
    {
        using var api = new ApiFactoryWithFakes();
        var user = LogInWithToken(api);
        var firstNameWithInvisibleCharacter = "Éli" + (char)0x200B + "se";

        var response = await user.Client.PostAsJsonAsync(NameEndpoint, new { lastName = new string('a', 51), firstName = firstNameWithInvisibleCharacter });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorMessages.PersonalNameBreaksRules, await ReadFieldErrorAsync(response, "lastName"));
        Assert.Equal(ErrorMessages.PersonalNameBreaksRules, await ReadFieldErrorAsync(response, "firstName"));
        Assert.Null(user.Account.LastName);
    }

    // Toute route qui peut recevoir un corps (POST, PUT, DELETE) déclare une des limites de taille de l'API : une nouvelle route ne
    // peut pas l'oublier, ni en choisir une plus grande. Seules les trois routes qui reçoivent un texte du support ont droit à la
    // plus grande : un message ou une réponse y compte jusqu'à 5 000 caractères.
    [Fact]
    public void EveryWriteRouteDeclaresASizeLimit()
    {
        using var api = new ApiFactoryWithFakes();
        var routeProvider = api.Services.GetRequiredService<IActionDescriptorCollectionProvider>();
        var allowedLimits = new List<long?> { RequestSizeConfiguration.MaximumAccountRequestBytes, RequestSizeConfiguration.MaximumCategoryRequestBytes };
        var supportRoutes = new List<string>
        {
            "api/support-requests", "api/support-requests/visitor", "api/admin/support-requests/{requestId:guid}/responses"
        };
        var writeMethods = new List<string> { HttpMethods.Post, HttpMethods.Put, HttpMethods.Delete };
        var routesWithoutLimit = new List<string>();
        var writeRouteCount = 0;

        foreach (var route in routeProvider.ActionDescriptors.Items)
        {
            var httpMethods = route.EndpointMetadata.OfType<IHttpMethodMetadata>().SelectMany(metadata => metadata.HttpMethods);
            var sizeLimit = route.EndpointMetadata.OfType<IRequestSizeLimitMetadata>().LastOrDefault();

            if (httpMethods.Intersect(writeMethods).Any())
            {
                writeRouteCount = writeRouteCount + 1;

                var isSupportRouteWithItsLimit = supportRoutes.Contains(route.AttributeRouteInfo!.Template!)
                    && sizeLimit?.MaxRequestBodySize == RequestSizeConfiguration.MaximumSupportRequestBytes;

                if (!allowedLimits.Contains(sizeLimit?.MaxRequestBodySize) && !isSupportRouteWithItsLimit)
                {
                    routesWithoutLimit.Add(route.AttributeRouteInfo!.Template!);
                }
            }
        }

        Assert.Empty(routesWithoutLimit);
        Assert.True(writeRouteCount >= 19, "L'inventaire n'a trouvé que " + writeRouteCount + " routes : il ne regarde plus les bonnes.");
    }
}
