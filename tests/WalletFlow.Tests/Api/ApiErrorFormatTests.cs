using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Controllers;

namespace WalletFlow.Tests.Api;

// Vérifie le format unique des erreurs, en mode production : un titre en français,
// des clés stables, et jamais un nom interne du code ni un texte du visiteur (SS §10). Les routes publiques le montrent sans
// jeton : la demande de support d'un visiteur et le lien du support qui désactive la double authentification.
public class ApiErrorFormatTests
{
    private const string VisitorEndpoint = "/api/support-requests/visitor";
    private const string SupportLinkEndpoint = "/api/account/disable-two-factor";
    private const string Message = "Bonjour, j'ai perdu mon téléphone.";

    // Vérifie le format commun d'une erreur et renvoie le texte de la réponse.
    private static async Task<string> AssertFrenchProblemTitleAsync(
        HttpResponseMessage response,
        HttpStatusCode statusCode,
        string frenchTitle)
    {
        Assert.Equal(statusCode, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var responseText = await response.Content.ReadAsStringAsync();
        var jsonDocument = JsonDocument.Parse(responseText);
        Assert.Equal(frenchTitle, jsonDocument.RootElement.GetProperty("title").GetString());
        Assert.Equal((int)statusCode, jsonDocument.RootElement.GetProperty("status").GetInt32());

        return responseText;
    }

    [Fact]
    public async Task UnknownWebsiteAddressOfTheApiGivesFrenchProblem()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        var response = await client.GetAsync("/adresse-inconnue");

        await AssertFrenchProblemTitleAsync(response, HttpStatusCode.NotFound, "Cette adresse n'existe pas.");
        SecurityHeadersAssertions.AssertExactSecurityHeaders(response);
    }

    [Fact]
    public async Task WrongHttpMethodGivesFrenchProblem()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        var response = await client.GetAsync(VisitorEndpoint);

        await AssertFrenchProblemTitleAsync(response, HttpStatusCode.MethodNotAllowed, "Cette action n'est pas possible à cette adresse.");
    }

    [Fact]
    public async Task WrongContentTypeGivesFrenchProblem()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        var response = await client.PostAsync(
            VisitorEndpoint,
            new StringContent("contactEmail=visiteur@exemple.test", Encoding.UTF8, "text/plain"));

        await AssertFrenchProblemTitleAsync(response, HttpStatusCode.UnsupportedMediaType, "Le format de la requête n'est pas accepté.");
    }

    // Le dépassement d'une limite de débit n'a pas de contenu : il reçoit quand même le format commun.
    [Fact]
    public async Task RequestOverTheRateLimitGivesFrenchProblem()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        for (var requestNumber = 1; requestNumber <= 3; requestNumber++)
        {
            await client.PostAsJsonAsync(VisitorEndpoint, new { contactEmail = "visiteur" + requestNumber + "@exemple.test", message = Message });
        }

        var response = await client.PostAsJsonAsync(VisitorEndpoint, new { contactEmail = "visiteur4@exemple.test", message = Message });

        await AssertFrenchProblemTitleAsync(response, HttpStatusCode.TooManyRequests, "Trop de demandes. Réessaie plus tard.");
        await TooManyRequestsAssertions.AssertTooManyRequestsWithinAsync(response, TimeSpan.FromHours(1));
    }

    // Chaque erreur porte le lien qui décrit son code : celui d'ASP.NET Core reste, seul le 429 reçoit le sien.
    [Fact]
    public async Task EveryErrorKeepsTheLinkOfItsCode()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        var refused = await client.PostAsJsonAsync(VisitorEndpoint, new { contactEmail = "sans-arobase", message = Message });
        var unknown = await client.GetAsync("/api/adresse-inconnue");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.1", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("type").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.5.5", JsonDocument.Parse(await unknown.Content.ReadAsStringAsync()).RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task UnexpectedFailureOfTheApiGivesFrenchProblem()
    {
        using var productionApi = new ApiFactoryInProduction();
        productionApi.SupportRepository.IsDown = true;
        var client = productionApi.CreateClient();

        var response = await client.PostAsJsonAsync(VisitorEndpoint, new { contactEmail = "visiteur@exemple.test", message = Message });

        await AssertFrenchProblemTitleAsync(response, HttpStatusCode.InternalServerError, "Une erreur est survenue. Réessaie plus tard.");
    }

    // Le champ refusé garde sa clé stable et son message en français.
    [Fact]
    public async Task RefusedFieldKeepsItsStableKeyAndItsFrenchMessage()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        var response = await client.PostAsJsonAsync(VisitorEndpoint, new { contactEmail = "adresse-sans-arobase", message = Message });

        var responseText = await AssertFrenchProblemTitleAsync(response, HttpStatusCode.BadRequest, ApiErrorConfiguration.RefusedRequestTitle);
        var errors = JsonDocument.Parse(responseText).RootElement.GetProperty("errors");
        Assert.Equal("L'adresse e-mail n'est pas valide.", errors.GetProperty("contactEmail")[0].GetString());
    }

    // Une requête illisible donne toujours la même erreur, quel que soit son contenu : aucune clé ne dépend du visiteur.
    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("{\"contactEmail\":")]
    [InlineData("\"texte\"")]
    [InlineData("123")]
    [InlineData("{\"contactEmail\":1,\"message\":2}")]
    [InlineData("{\"<script>alert(1)</script>\":}")]
    [InlineData("{\"contactEmail\":\"visiteur@exemple.test\",\"<img src=x onerror=alert(1)>\":[")]
    [InlineData("{\"contactEmail\":\"visiteur@exemple.test\",\"message\":\"Bonjour \\ud83dbcdefghij\"}")] // moitié d'emoji seule
    public async Task UnreadableRequestAlwaysGivesTheSameGenericError(string unreadableBody)
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        var response = await client.PostAsync(VisitorEndpoint, new StringContent(unreadableBody, Encoding.UTF8, "application/json"));

        var responseText = await AssertFrenchProblemTitleAsync(response, HttpStatusCode.BadRequest, ApiErrorConfiguration.RefusedRequestTitle);

        var errors = JsonDocument.Parse(responseText).RootElement.GetProperty("errors");
        var errorProperty = Assert.Single(errors.EnumerateObject());
        Assert.Equal("general", errorProperty.Name);
        var errorMessage = Assert.Single(errorProperty.Value.EnumerateArray());
        Assert.Equal(ApiErrorConfiguration.UnreadableRequestMessage, errorMessage.GetString());

        Assert.DoesNotContain("<script>", responseText);
        Assert.DoesNotContain("<img", responseText);
        Assert.DoesNotContain("WalletFlow", responseText);
        Assert.DoesNotContain(ReadParameterName(typeof(SupportRequestsController), nameof(SupportRequestsController.SendAsVisitor)), responseText);
        Assert.DoesNotContain("System.Text.Json", responseText);
        Assert.Empty(productionApi.SupportRepository.SavedRequests);
        SecurityHeadersAssertions.AssertExactSecurityHeaders(response);
    }

    // Un champ d'un mauvais type n'est pas un champ manquant : il donne l'erreur générique, sans citer son chemin JSON.
    [Fact]
    public async Task SupportLinkRouteUsesTheSameFormatForUnreadableRequest()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();

        var response = await client.PostAsync(
            SupportLinkEndpoint,
            new StringContent("{\"token\":[],\"password\":{}}", Encoding.UTF8, "application/json"));

        var responseText = await AssertFrenchProblemTitleAsync(response, HttpStatusCode.BadRequest, ApiErrorConfiguration.RefusedRequestTitle);
        Assert.DoesNotContain("$", responseText);
        Assert.DoesNotContain(ReadParameterName(typeof(TwoFactorSupportLinkController), nameof(TwoFactorSupportLinkController.DisableTwoFactor)), responseText);
        Assert.Contains(ApiErrorConfiguration.UnreadableRequestMessage, responseText);
    }

    // Nom que le code donne au corps de la requête d'une action : un détail interne, qui ne doit jamais sortir dans une réponse.
    // Il est lu dans le code : le test reste juste si ce nom change. Le jeton d'annulation ne vient pas du corps.
    private static string ReadParameterName(Type controllerType, string actionName)
    {
        var action = controllerType.GetMethod(actionName)
            ?? throw new InvalidOperationException("L'action " + actionName + " n'existe pas.");
        return action.GetParameters().Single(parameter => parameter.ParameterType != typeof(CancellationToken)).Name
            ?? throw new InvalidOperationException("Le paramètre de l'action " + actionName + " n'a pas de nom.");
    }
}
