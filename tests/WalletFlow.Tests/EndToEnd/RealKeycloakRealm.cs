using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.IdentityModel.Tokens;

namespace WalletFlow.Tests.EndToEnd;

// Un realm jetable dans le vrai Keycloak local (étape B5, stratégie §12), copié tel quel du realm du dépôt, pour les parcours lancés
// sur demande : KEYCLOAK_TESTS=1, avec le mot de passe de l'administrateur temporaire de compose (KEYCLOAK_ADMIN_PASSWORD). Les
// tests se connectent comme l'application : la page de connexion de Keycloak, PKCE S256, puis l'échange du code par le client
// walletflow-mobile. Un mot de passe envoyé tel quel (flux direct) ne convient pas : Keycloak 26.8 ne met pas alors auth_time dans
// le jeton d'accès, et l'API le refuse. Le realm est effacé à la fin.
public sealed class RealKeycloakRealm : IAsyncDisposable
{
    public const string MobileClient = "walletflow-mobile";
    public const string SkipReason =
        "Parcours avec un vrai Keycloak : lancés seulement avec KEYCLOAK_TESTS=1 et KEYCLOAK_ADMIN_PASSWORD, Keycloak de compose démarré.";

    private readonly HttpClient http;
    private readonly string baseAddress;
    private readonly string adminToken;
    private readonly string redirectUri;

    // Garde le client HTTP, l'adresse de Keycloak, le jeton de l'administrateur et les valeurs du realm créé.
    private RealKeycloakRealm(HttpClient http, string baseAddress, string adminToken, string name, string issuer, string serverSecret, string redirectUri)
    {
        this.http = http;
        this.baseAddress = baseAddress;
        this.adminToken = adminToken;
        this.redirectUri = redirectUri;
        Name = name;
        Issuer = issuer;
        ServerSecret = serverSecret;
    }

    // Vrai si les parcours avec un vrai Keycloak sont demandés.
    public static bool IsRequested => Environment.GetEnvironmentVariable("KEYCLOAK_TESTS") == "1";

    public string Name { get; }

    // L'émetteur des jetons du realm, tel que Keycloak l'écrit, et le secret de son client walletflow-serveur.
    public string Issuer { get; }
    public string ServerSecret { get; }

    // Crée le realm d'essai à partir du realm du dépôt, et lit son émetteur et le secret de walletflow-serveur. Lève une erreur si
    // Keycloak ne répond pas : un parcours demandé ne passe jamais pour réussi sans lui.
    public static async Task<RealKeycloakRealm> CreateAsync()
    {
        var baseAddress = Environment.GetEnvironmentVariable("KEYCLOAK_URL") ?? "http://localhost:8180";
        var password = Environment.GetEnvironmentVariable("KEYCLOAK_ADMIN_PASSWORD")
            ?? throw new InvalidOperationException("KEYCLOAK_ADMIN_PASSWORD manque : " + SkipReason);
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var adminToken = await ReadTokenAsync(http, baseAddress + "/realms/master/protocol/openid-connect/token", new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = "admin-cli",
            ["username"] = Environment.GetEnvironmentVariable("KEYCLOAK_ADMIN_USER") ?? "admin",
            ["password"] = password
        });

        var name = "walletflow-b5-" + Guid.NewGuid().ToString("N")[..8];
        var realm = JsonNode.Parse(await File.ReadAllTextAsync(FindRealmFile()))!.AsObject();
        var redirectUri = PrepareTestRealm(realm, name);
        using (var created = await SendAdminAsync(http, adminToken, HttpMethod.Post, baseAddress + "/admin/realms", realm))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var issuer = (await http.GetFromJsonAsync<JsonObject>(baseAddress + "/realms/" + name + "/.well-known/openid-configuration"))!["issuer"]!.GetValue<string>();
        var clients = await GetAdminAsync<JsonArray>(http, adminToken, baseAddress + "/admin/realms/" + name + "/clients?clientId=walletflow-serveur");
        var secret = await GetAdminAsync<JsonObject>(http, adminToken, baseAddress + "/admin/realms/" + name + "/clients/" + clients[0]!["id"] + "/client-secret");

        return new RealKeycloakRealm(http, baseAddress, adminToken, name, issuer, secret["value"]!.GetValue<string>(), redirectUri);
    }

    // Crée un compte à l'adresse confirmée, avec ce mot de passe et ces autres moyens de connexion importés, et rend son identifiant
    // (sub).
    public async Task<Guid> CreateUserAsync(string email, string password, params JsonObject[] importedCredentials)
    {
        var credentials = new JsonArray(new JsonObject { ["type"] = "password", ["value"] = password, ["temporary"] = false });
        foreach (var credential in importedCredentials)
        {
            credentials.Add(credential);
        }

        var user = new JsonObject
        {
            ["username"] = email,
            ["email"] = email,
            ["enabled"] = true,
            ["emailVerified"] = true,
            ["credentials"] = credentials
        };
        using var response = await SendAdminAsync(http, adminToken, HttpMethod.Post, AdminAddress("/users"), user);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return Guid.Parse(response.Headers.Location!.Segments[^1]);
    }

    // Une passkey à importer avec ce nom : une vraie ligne de Keycloak, de type webauthn-passwordless, que l'API voit et retire comme
    // une autre, mais dont la clé publique est fausse : elle ne sert pas à se connecter.
    public static JsonObject ImportedPasskey(string label)
    {
        var data = new JsonObject
        {
            ["aaguid"] = Guid.Empty.ToString(),
            ["credentialId"] = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16)),
            ["credentialPublicKey"] = "pQECAyYgASFYIA==",
            ["counter"] = 0,
            ["attestationStatementFormat"] = "none",
            ["transports"] = new JsonArray()
        };

        return new JsonObject
        {
            ["type"] = "webauthn-passwordless",
            ["userLabel"] = label,
            ["credentialData"] = data.ToJsonString(),
            ["secretData"] = "{}"
        };
    }

    // Une application d'authentification à importer, avec un secret jetable : la connexion par mot de passe demanderait alors son
    // code.
    public static JsonObject ImportedAuthenticatorApp()
    {
        return new JsonObject
        {
            ["type"] = "otp",
            ["userLabel"] = "Application d'essai",
            ["secretData"] = new JsonObject { ["value"] = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(20)) }.ToJsonString(),
            ["credentialData"] = new JsonObject
            {
                ["subType"] = "totp",
                ["digits"] = 6,
                ["counter"] = 0,
                ["period"] = 30,
                ["algorithm"] = "HmacSHA1"
            }.ToJsonString()
        };
    }

    // Donne les moyens de connexion du compte chez Keycloak : identifiant, type et date d'ajout, en UTC.
    public async Task<List<(Guid Id, string Type, DateTime CreatedAt)>> ReadCredentialsAsync(Guid subject)
    {
        var credentials = await GetAdminAsync<JsonArray>(http, adminToken, AdminAddress("/users/" + subject + "/credentials"));

        return credentials.Select(credential => (
            Guid.Parse(credential!["id"]!.GetValue<string>()),
            credential["type"]!.GetValue<string>(),
            DateTimeOffset.FromUnixTimeMilliseconds(credential["createdDate"]!.GetValue<long>()).UtcDateTime)).ToList();
    }

    // Change l'adresse du compte chez Keycloak, déjà confirmée, comme après un lien de changement d'adresse.
    public async Task ChangeEmailAsync(Guid subject, string email)
    {
        var user = await GetAdminAsync<JsonObject>(http, adminToken, AdminAddress("/users/" + subject));
        user["email"] = email;
        user["emailVerified"] = true;
        using var response = await SendAdminAsync(http, adminToken, HttpMethod.Put, AdminAddress("/users/" + subject), user);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // Vrai si le compte existe encore chez Keycloak.
    public async Task<bool> UserExistsAsync(Guid subject)
    {
        using var response = await SendAdminAsync(http, adminToken, HttpMethod.Get, AdminAddress("/users/" + subject), null);

        return response.StatusCode == HttpStatusCode.OK;
    }

    // Se connecte comme l'application : ouvre la page de connexion avec PKCE S256, envoie l'adresse et le mot de passe, lit le code
    // dans la redirection vers l'application, puis l'échange. Rend la réponse de Keycloak (jetons d'accès, d'identité et de
    // rafraîchissement).
    public async Task<JsonObject> LogInAsync(string email, string password)
    {
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        // Keycloak pose ses cookies de connexion avec « Secure » même sur http://localhost, qu'un navigateur traite comme sûr ;
        // .NET ne les renverrait pas en HTTP : ils sont recopiés à la main.
        using var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };
        using var browser = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        var authorization = baseAddress + "/realms/" + Name + "/protocol/openid-connect/auth?" + string.Join("&", new Dictionary<string, string>
        {
            ["client_id"] = MobileClient,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = "openid",
            ["state"] = Guid.NewGuid().ToString("N"),
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256"
        }.Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)));

        using var opened = await browser.GetAsync(authorization);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var cookies = string.Join("; ", opened.Headers.TryGetValues("Set-Cookie", out var setCookies)
            ? setCookies.Select(cookie => cookie.Split(';')[0])
            : []);
        var loginPage = await opened.Content.ReadAsStringAsync();
        var action = WebUtility.HtmlDecode(Regex.Match(loginPage, "<form[^>]*id=\"kc-form-login\"[^>]*action=\"([^\"]+)\"").Groups[1].Value);
        Assert.False(string.IsNullOrEmpty(action), "Formulaire de connexion de Keycloak introuvable.");
        using var form = new HttpRequestMessage(HttpMethod.Post, action)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = email,
                ["password"] = password,
                ["credentialId"] = string.Empty
            })
        };
        form.Headers.Add("Cookie", cookies);
        using var submitted = await browser.SendAsync(form);
        var location = submitted.Headers.Location?.ToString() ?? string.Empty;
        Assert.True(location.StartsWith(redirectUri, StringComparison.Ordinal), "Keycloak n'a pas renvoyé vers l'application (HTTP " + (int)submitted.StatusCode + ").");
        var code = Regex.Match(location, "[?&]code=([^&]+)").Groups[1].Value;

        return await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = MobileClient,
            ["redirect_uri"] = redirectUri,
            ["code"] = Uri.UnescapeDataString(code),
            ["code_verifier"] = verifier
        });
    }

    // Rafraîchit les jetons. Rend le code HTTP de Keycloak : 400 si la session est fermée.
    public async Task<HttpStatusCode> RefreshAsync(string refreshToken)
    {
        using var response = await http.PostAsync(TokenAddress(), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = MobileClient,
            ["refresh_token"] = refreshToken
        }));

        return response.StatusCode;
    }

    // Demande un jeton au compte de service de walletflow-serveur, comme l'API.
    public async Task<string> ServerTokenAsync()
    {
        var answer = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = "walletflow-serveur",
            ["client_secret"] = ServerSecret
        });

        return answer["access_token"]!.GetValue<string>();
    }

    // Efface le realm d'essai, avec ses comptes (nom imposé par .NET).
    public async ValueTask DisposeAsync()
    {
        using (await SendAdminAsync(http, adminToken, HttpMethod.Delete, baseAddress + "/admin/realms/" + Name, null))
        {
        }

        http.Dispose();
    }

    // Copie le realm du dépôt sous ce nom : ses flux reçoivent de nouveaux identifiants, uniques sur tout le serveur, et ses
    // clients les suivent. Rend l'adresse de retour de l'application mobile.
    private static string PrepareTestRealm(JsonObject realm, string name)
    {
        realm["realm"] = name;
        var newIds = new Dictionary<string, string>();
        foreach (var flow in realm["authenticationFlows"]?.AsArray() ?? new JsonArray())
        {
            if (flow?["id"]?.GetValue<string>() is string id)
            {
                newIds[id] = Guid.NewGuid().ToString();
                flow["id"] = newIds[id];
            }
        }

        var clients = realm["clients"]!.AsArray();
        foreach (var client in clients)
        {
            if (client?["authenticationFlowBindingOverrides"] is JsonObject overrides)
            {
                foreach (var binding in overrides.Select(pair => pair.Key).ToList())
                {
                    var flowId = overrides[binding]!.GetValue<string>();
                    overrides[binding] = newIds.GetValueOrDefault(flowId, flowId);
                }
            }
        }

        var mobile = clients.Single(client => client?["clientId"]?.GetValue<string>() == MobileClient)!;

        return mobile["redirectUris"]![0]!.GetValue<string>();
    }

    // Trouve le fichier du realm : KEYCLOAK_REALM_FILE, sinon keycloak/realm/realm-walletflow.json à la racine du dépôt.
    private static string FindRealmFile()
    {
        var configured = Environment.GetEnvironmentVariable("KEYCLOAK_REALM_FILE");
        if (!string.IsNullOrEmpty(configured))
        {
            return configured;
        }

        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "WalletFlow-Backend.sln")))
            {
                return Path.Combine(folder.FullName, "keycloak", "realm", "realm-walletflow.json");
            }
        }

        throw new InvalidOperationException("La racine du dépôt est introuvable : donne KEYCLOAK_REALM_FILE.");
    }

    // Donne l'adresse d'une ressource de l'API d'administration du realm d'essai.
    private string AdminAddress(string path)
    {
        return baseAddress + "/admin/realms/" + Name + path;
    }

    // Donne l'adresse des jetons du realm d'essai.
    private string TokenAddress()
    {
        return baseAddress + "/realms/" + Name + "/protocol/openid-connect/token";
    }

    // Demande des jetons au realm d'essai, et rend la réponse lue.
    private async Task<JsonObject> PostTokenAsync(Dictionary<string, string> form)
    {
        using var response = await http.PostAsync(TokenAddress(), new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    // Demande un jeton à cette adresse, et rend le jeton d'accès.
    private static async Task<string> ReadTokenAsync(HttpClient http, string address, Dictionary<string, string> form)
    {
        using var response = await http.PostAsync(address, new FormUrlEncodedContent(form));
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException("Keycloak a refusé la connexion de l'administrateur (HTTP " + (int)response.StatusCode + ").");
        }

        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["access_token"]!.GetValue<string>();
    }

    // Lit une ressource de l'API d'administration.
    private static async Task<T> GetAdminAsync<T>(HttpClient http, string adminToken, string address)
        where T : JsonNode
    {
        using var response = await SendAdminAsync(http, adminToken, HttpMethod.Get, address, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (T)JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    // Envoie une demande à l'API d'administration, avec ce corps JSON s'il y en a un.
    private static async Task<HttpResponseMessage> SendAdminAsync(HttpClient http, string adminToken, HttpMethod method, string address, JsonNode? body)
    {
        using var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);
        if (body != null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        return await http.SendAsync(request);
    }
}
