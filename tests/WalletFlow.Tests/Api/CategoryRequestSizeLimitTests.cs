using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Domain.AccountsAndCategories;
using static WalletFlow.Tests.Api.KeycloakTokenLogin;

namespace WalletFlow.Tests.Api;

// Vérifie la limite de taille des routes des catégories avec le vrai serveur Kestrel, en HTTPS et en mode production.
// Le serveur de test n'applique pas cette limite, et ces routes demandent un jeton de Keycloak, qui ne voyage qu'en HTTPS. Le
// certificat est créé pour le test, et le client n'accepte que lui.
public sealed class CategoryRequestSizeLimitTests : IDisposable
{
    private readonly X509Certificate2 certificate = ThrowawayHttpsCertificate.Create();
    private readonly ApiFactoryInProduction api = new ApiFactoryInProduction();

    // Démarre la vraie API sur un port libre, en HTTPS avec le certificat du test.
    public CategoryRequestSizeLimitTests()
    {
        api.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listenOptions => listenOptions.UseHttps(certificate)));
        api.StartServer();
    }

    // Arrête l'API et oublie le certificat (nom imposé par le framework).
    public void Dispose()
    {
        api.Dispose();
        certificate.Dispose();
    }

    // Ajoute le compte des tests avec ses catégories par défaut, et rend un client qui parle HTTPS à la vraie API avec son jeton,
    // et n'accepte que le certificat du test.
    private HttpClient LogInWithCategories()
    {
        var (account, subject, installation) = AddTokenAccount(api);
        api.CategoryRepository.SavedCategories.AddRange(DefaultCategories.CreateForUser(account.Id));
        var address = api.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (message, serverCertificate, chain, errors) =>
                serverCertificate?.Thumbprint == certificate.Thumbprint
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri(address) };
        SendTokenFrom(client, api, subject, account.Email, installation);

        return client;
    }

    // Envoie ce texte JSON tel quel.
    private static async Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string address, string json)
    {
        var request = new HttpRequestMessage(method, address)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        return await client.SendAsync(request);
    }

    // Une requête trop grosse reçoit 413, sans détail technique, et ne change rien : la création, le nom et le budget.
    [Fact]
    public async Task CategoryRequestsBiggerThanTheLimitAreRefusedWithPayloadTooLarge()
    {
        var client = LogInWithCategories();
        var leisure = api.CategoryRepository.SavedCategories.Single(category => category.Name == "Loisirs");
        var padding = new string('a', 2000);

        var creation = await SendJsonAsync(client, HttpMethod.Post, "/api/categories", "{\"name\":\"" + padding + "\"}");
        var rename = await SendJsonAsync(client, HttpMethod.Put, "/api/categories/" + leisure.Id + "/name", "{\"name\":\"" + padding + "\"}");
        var budget = await SendJsonAsync(client, HttpMethod.Put, "/api/categories/" + leisure.Id + "/budget", "{\"monthlyBudgetInCents\":3000,\"bourrage\":\"" + padding + "\"}");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, creation.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rename.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, budget.StatusCode);
        var responseText = await creation.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Request body too large", responseText);
        Assert.DoesNotContain("1024", responseText);
        Assert.Equal(8, api.CategoryRepository.SavedCategories.Count);
        Assert.Equal("Loisirs", leisure.Name);
        Assert.Null(leisure.MonthlyBudgetInCents);
    }

    // La plus grosse requête valable, le plus long nom écrit en \uXXXX, passe sur le vrai serveur.
    // Ce test prouve aussi que le jeton de Keycloak et l'installation marchent en vrai HTTPS, en mode production.
    [Fact]
    public async Task BiggestValidCategoryRequestPassesOverRealHttps()
    {
        var client = LogInWithCategories();
        var escapedEmoji = "\\" + "ud83d" + "\\" + "ude00";
        var json = "{\"name\":\"" + string.Concat(Enumerable.Repeat(escapedEmoji, CategoryRules.MaximumNameLength)) + "\"}";

        var response = await SendJsonAsync(client, HttpMethod.Post, "/api/categories", json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(9, api.CategoryRepository.SavedCategories.Count);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/categories")).StatusCode);
    }
}
