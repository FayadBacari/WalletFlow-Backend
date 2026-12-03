using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using WalletFlow.Api.Authentication;
using WalletFlow.Tests.Infrastructure;

namespace WalletFlow.Tests.EndToEnd;

// Les gestes des parcours par jeton de Keycloak (étapes B2 à B4) : envoyer une requête comme l'application, créer un profil et
// enregistrer son installation, lire une erreur ou un état en base.
public static class KeycloakJourneySteps
{
    public const string ProfileEndpoint = "/api/account/profile";
    public const string CategoriesEndpoint = "/api/categories";
    public const string DevicesEndpoint = "/api/devices/";

    // Envoie une requête avec ce jeton dans l'en-tête Authorization, et ce corps JSON s'il y en a un.
    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token != null)
        {
            request.Headers.Authorization = KeycloakTestTokens.AsHeader(token);
            if (ReadSubject(token) is Guid subject)
            {
                request.Headers.Add(WalletFlowAuthentication.InstallationHeader, InstallationOf(subject).ToString());
            }
        }

        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    // Crée le profil du compte de ce jeton, les deux cases des CGU cochées, puis enregistre l'installation de ce compte, comme
    // l'application juste après. Le compte du jeton est d'abord ajouté au faux Keycloak s'il n'y est pas : tout jeton que
    // Keycloak signe vient d'un compte qui existe chez lui. Rend la réponse de la création.
    public static async Task<HttpResponseMessage> CreateProfileAsync(ApiFactoryWithKeycloakTokens api, HttpClient client, string token)
    {
        var claims = new JsonWebToken(token);
        if (Guid.TryParse(claims.Subject, out var subject) && api.Keycloak.Get(subject) == null)
        {
            api.Keycloak.Add(subject, claims.TryGetPayloadValue<string>("email", out var email) ? email : string.Empty);
        }

        var created = await SendAsync(client, HttpMethod.Post, ProfileEndpoint, token, new { acceptsTerms = true, confirmsAdult = true });
        if (created.StatusCode == HttpStatusCode.OK)
        {
            var registered = await SendAsync(client, HttpMethod.Put, DevicesEndpoint + InstallationOf(subject), token);
            Assert.Equal(HttpStatusCode.NoContent, registered.StatusCode);
        }

        return created;
    }

    // Lit le compte Keycloak d'un jeton, sans le vérifier, ou null si le jeton est illisible : les tests en envoient de mal faits.
    public static Guid? ReadSubject(string token)
    {
        try
        {
            return Guid.TryParse(new JsonWebToken(token).Subject, out var subject) ? subject : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // L'installation de l'application que les tests prêtent à ce compte Keycloak, toujours la même.
    public static Guid InstallationOf(Guid subject)
    {
        return new Guid(SHA256.HashData(subject.ToByteArray())[..16]);
    }

    // Écrit en base la date de la demande de suppression du profil de ce compte Keycloak.
    public static async Task SetDeletionRequestedAtAsync(Guid subject, DateTime requestedAt)
    {
        await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
        await databaseContext.Database.ExecuteSqlAsync($"UPDATE utilisateur SET date_demande_suppression = {requestedAt} WHERE sujet_keycloak = {subject}");
    }

    // Lit en base la date de la demande de suppression du profil de ce compte Keycloak.
    public static async Task<DateTime?> ReadDeletionRequestedAtAsync(Guid subject)
    {
        await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();

        return (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == subject)).DeletionRequestedAt;
    }

    // Lit les clés de « errors » d'une erreur.
    public static async Task<List<string>> ReadErrorKeysAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

        return problem.GetProperty("errors").EnumerateObject().Select(error => error.Name).ToList();
    }

    // Crée le compte Keycloak et le profil de cette adresse, avec ses 8 catégories, enregistre son installation, et rend un client
    // qui envoie son jeton et son installation à chaque requête, comme l'application.
    public static async Task<HttpClient> CreateKeycloakUserAsync(ApiFactoryWithKeycloakTokens api, string email)
    {
        var subject = Guid.NewGuid();
        var token = KeycloakTestTokens.Create(subject, email);
        var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, token)).StatusCode);
        client.DefaultRequestHeaders.Authorization = KeycloakTestTokens.AsHeader(token);
        client.DefaultRequestHeaders.Add(WalletFlowAuthentication.InstallationHeader, InstallationOf(subject).ToString());

        return client;
    }

    // Envoie une requête avec ce jeton, et cet en-tête d'installation écrit tel quel ; null l'omet.
    public static async Task<HttpResponseMessage> SendWithInstallationAsync(HttpClient client, HttpMethod method, string path, string token, params string[]? installations)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = KeycloakTestTokens.AsHeader(token);
        foreach (var installation in installations ?? [])
        {
            request.Headers.TryAddWithoutValidation(WalletFlowAuthentication.InstallationHeader, installation);
        }

        return await client.SendAsync(request);
    }
}
