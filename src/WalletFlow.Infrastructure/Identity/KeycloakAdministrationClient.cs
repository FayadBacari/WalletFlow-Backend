using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Infrastructure.Identity;

// Appelle l'API d'administration de Keycloak avec le compte de service de l'API (client walletflow-serveur, stratégie §5.6 et
// §5.7). Son jeton est gardé jusqu'à 30 secondes avant sa fin. Une panne réseau, un délai dépassé, une réponse illisible ou un
// code inattendu lève KeycloakUnavailableException, sans adresse ni secret dans le message.
public sealed class KeycloakAdministrationClient : IKeycloakAccounts, IDisposable
{
    // Taille la plus grande d'une réponse lue : une liste de 200 comptes tient largement dedans.
    public const int MaximumResponseBytes = 1_000_000;

    private const string OtpCredential = "otp";
    private const string RecoveryCodesCredential = "recovery-authn-codes";
    private const string PasskeyCredential = "webauthn-passwordless";
    private const string PasswordCredential = "password";
    private const string UpdatePasswordAction = "UPDATE_PASSWORD";
    private const string TemporaryLockoutEvent = "USER_DISABLED_BY_TEMPORARY_LOCKOUT";
    private const string PermanentLockoutEvent = "USER_DISABLED_BY_PERMANENT_LOCKOUT";
    private const string ServiceAccountPrefix = "service-account-";
    private const int PageSize = 200;

    // Au plus ce nombre de pages d'événements lues en un appel : 10 000 connexions, bien plus qu'entre deux passages.
    private const int MaximumEventPages = 50;
    private static readonly TimeSpan TokenMargin = TimeSpan.FromSeconds(30);

    private readonly HttpClient httpClient;
    private readonly Uri tokenAddress;
    private readonly Uri logoutAddress;
    private readonly string adminAddress;
    private readonly string clientId;
    private readonly string clientSecret;
    private readonly TimeProvider clock;
    private readonly ILogger<KeycloakAdministrationClient> logger;
    private readonly SemaphoreSlim tokenLock = new SemaphoreSlim(1, 1);
    private string? accessToken;
    private DateTime accessTokenEndsAt;

    // Reçoit le client HTTP, l'émetteur des jetons (l'adresse du realm), l'identifiant et le secret du client de l'API.
    public KeycloakAdministrationClient(
        HttpClient httpClient,
        string issuer,
        string clientId,
        string clientSecret,
        TimeProvider clock,
        ILogger<KeycloakAdministrationClient> logger)
    {
        this.httpClient = httpClient;
        tokenAddress = new Uri(issuer + "/protocol/openid-connect/token");
        logoutAddress = new Uri(issuer + "/protocol/openid-connect/logout");
        adminAddress = FindAdminAddress(issuer);
        this.clientId = clientId;
        this.clientSecret = clientSecret;
        this.clock = clock;
        this.logger = logger;
    }

    // Donne l'adresse de l'API d'administration du realm : « …/realms/walletflow » devient « …/admin/realms/walletflow ».
    public static string FindAdminAddress(string issuer)
    {
        var realmsAt = issuer.LastIndexOf("/realms/", StringComparison.Ordinal);
        if (realmsAt < 0)
        {
            throw new ArgumentException("L'émetteur n'est pas l'adresse d'un realm de Keycloak.", nameof(issuer));
        }

        return issuer[..realmsAt] + "/admin" + issuer[realmsAt..];
    }

    // Lit le compte, ses moyens de connexion et son blocage. Renvoie null s'il n'existe plus.
    public async Task<KeycloakAccount?> FindAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        var user = await GetJsonAsync("/users/" + keycloakSubject, cancellationToken);
        if (user == null)
        {
            return null;
        }

        var credentials = await GetJsonAsync("/users/" + keycloakSubject + "/credentials", cancellationToken);
        var lockout = await GetJsonAsync("/attack-detection/brute-force/users/" + keycloakSubject, cancellationToken);
        if (credentials == null || lockout == null)
        {
            return null;
        }

        return ReadAccount(user.Value, credentials.Value, lockout.Value);
    }

    // Cherche le compte de cette adresse exacte, puis lit son état.
    public async Task<KeycloakAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        var users = await GetJsonAsync("/users?exact=true&briefRepresentation=true&email=" + Uri.EscapeDataString(email), cancellationToken);
        if (users == null)
        {
            return null;
        }

        foreach (var user in users.Value.EnumerateArray())
        {
            if (string.Equals(ReadString(user, "email"), email, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParse(ReadString(user, "id"), out var subject))
            {
                return await FindAsync(subject, cancellationToken);
            }
        }

        return null;
    }

    // Ferme toutes les sessions du compte. Un compte qui n'existe plus n'a plus de session.
    public async Task LogOutEverywhereAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        await SendWithoutAnswerAsync(HttpMethod.Post, "/users/" + keycloakSubject + "/logout", cancellationToken);
    }

    // Efface le compte. Un compte déjà effacé ne change rien.
    public async Task DeleteAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        await SendWithoutAnswerAsync(HttpMethod.Delete, "/users/" + keycloakSubject, cancellationToken);
    }

    // Lève le blocage du compte.
    public async Task UnlockAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        await SendWithoutAnswerAsync(HttpMethod.Delete, "/attack-detection/brute-force/users/" + keycloakSubject, cancellationToken);
    }

    // Retire l'application d'authentification et les codes de secours, chacun par son identifiant.
    public async Task RemoveTwoFactorAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        var credentials = await GetJsonAsync("/users/" + keycloakSubject + "/credentials", cancellationToken);
        if (credentials == null)
        {
            return;
        }

        foreach (var credential in credentials.Value.EnumerateArray())
        {
            var type = ReadString(credential, "type");
            if ((type == OtpCredential || type == RecoveryCodesCredential) && Guid.TryParse(ReadString(credential, "id"), out var credentialId))
            {
                await SendWithoutAnswerAsync(HttpMethod.Delete, "/users/" + keycloakSubject + "/credentials/" + credentialId, cancellationToken);
            }
        }
    }

    // Lit les moyens de connexion du compte et garde ses passkeys. Un compte qui n'existe plus n'en a aucune.
    public async Task<List<KeycloakPasskey>> ListPasskeysAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        var credentials = await GetJsonAsync("/users/" + keycloakSubject + "/credentials", cancellationToken);

        return credentials == null ? new List<KeycloakPasskey>() : ReadPasskeys(credentials.Value);
    }

    // Retire la passkey seulement si ce compte en a une avec cet identifiant : l'identifiant d'un autre moyen de connexion, ou
    // d'un autre compte, ne retire rien. Une passkey retirée entre-temps par une autre requête donne faux.
    public async Task<bool> RemovePasskeyAsync(Guid keycloakSubject, Guid passkeyId, CancellationToken cancellationToken = default)
    {
        var passkeys = await ListPasskeysAsync(keycloakSubject, cancellationToken);
        if (passkeys.All(passkey => passkey.Id != passkeyId))
        {
            return false;
        }

        var path = "/users/" + keycloakSubject + "/credentials/" + passkeyId;
        using var response = await SendAdminAsync(HttpMethod.Delete, path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        EnsureSuccess(response, path);
        return true;
    }

    // Demande un jeton avec ce mot de passe seul, par le flux réservé au client de l'API, puis referme aussitôt la session.
    public async Task<bool> IsPasswordRightAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        using var response = await SendFormAsync(tokenAddress, new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["username"] = email,
            ["password"] = password
        },
        cancellationToken);

        if (response.StatusCode == HttpStatusCode.OK)
        {
            var answer = await ReadJsonAsync(response, cancellationToken);
            if (ReadString(answer, "refresh_token") is string refreshToken)
            {
                await CloseSessionAsync(refreshToken, cancellationToken);
            }

            return true;
        }

        if (response.StatusCode == HttpStatusCode.BadRequest || response.StatusCode == HttpStatusCode.Unauthorized)
        {
            var answer = await ReadJsonAsync(response, cancellationToken);
            if (ReadString(answer, "error") == "invalid_grant")
            {
                return false;
            }
        }

        throw new KeycloakUnavailableException("Keycloak n'a pas vérifié le mot de passe (HTTP " + (int)response.StatusCode + ").");
    }

    // Parcourt les comptes non confirmés, page par page, et garde ceux créés avant la limite. Les comptes de service, sans
    // adresse, ne sont jamais rendus.
    public async Task<List<Guid>> FindUnconfirmedCreatedBeforeAsync(DateTime limit, int maximum, CancellationToken cancellationToken = default)
    {
        var found = new List<Guid>();
        for (var first = 0; found.Count < maximum; first += PageSize)
        {
            var page = await GetJsonAsync("/users?emailVerified=false&briefRepresentation=true&first=" + first + "&max=" + PageSize, cancellationToken);
            if (page == null || page.Value.GetArrayLength() == 0)
            {
                break;
            }

            foreach (var user in page.Value.EnumerateArray())
            {
                if (found.Count < maximum
                    && Guid.TryParse(ReadString(user, "id"), out var subject)
                    && ReadString(user, "email") != null
                    && !(ReadString(user, "username") ?? string.Empty).StartsWith(ServiceAccountPrefix, StringComparison.Ordinal)
                    && ReadMoment(user, "createdTimestamp") is DateTime createdAt
                    && createdAt < limit)
                {
                    found.Add(subject);
                }
            }

            if (page.Value.GetArrayLength() < PageSize)
            {
                break;
            }
        }

        return found;
    }

    // Compte les inscriptions non confirmées. Le filtre sur l'adresse (« @ ») écarte les comptes de service, qui n'en ont pas et
    // que Keycloak compte sinon parmi les adresses non confirmées.
    public async Task<int> CountUnconfirmedAsync(CancellationToken cancellationToken = default)
    {
        var count = await GetJsonAsync("/users/count?emailVerified=false&email=%40", cancellationToken);
        if (count is not { ValueKind: JsonValueKind.Number } || !count.Value.TryGetInt32(out var value))
        {
            throw new KeycloakUnavailableException("Keycloak a donné un nombre de comptes illisible.");
        }

        return value;
    }

    // Lit une page de la liste des comptes, avec leur adresse, sa confirmation, leur date de création et l'action qui attend
    // encore le mot de passe. La forme courte de la liste ne donne pas les actions en attente : la page demande la forme complète.
    public async Task<List<KeycloakListedAccount>> ListAsync(int first, int maximum, CancellationToken cancellationToken = default)
    {
        var page = await GetJsonAsync("/users?briefRepresentation=false&first=" + first + "&max=" + maximum, cancellationToken)
            ?? throw new KeycloakUnavailableException("Keycloak n'a pas donné la liste des comptes.");

        var accounts = new List<KeycloakListedAccount>();
        foreach (var user in page.EnumerateArray())
        {
            if (!Guid.TryParse(ReadString(user, "id"), out var subject))
            {
                throw new KeycloakUnavailableException("Keycloak a donné un compte sans identifiant.");
            }

            accounts.Add(new KeycloakListedAccount
            {
                Subject = subject,
                Email = ReadString(user, "email"),
                IsEmailConfirmed = user.TryGetProperty("emailVerified", out var verified) && verified.ValueKind == JsonValueKind.True,
                CreatedAt = ReadMoment(user, "createdTimestamp") ?? throw new KeycloakUnavailableException("Keycloak a donné un compte sans date de création."),
                IsAwaitingPassword = user.TryGetProperty("requiredActions", out var actions)
                    && actions.ValueKind == JsonValueKind.Array
                    && actions.EnumerateArray().Any(action => action.ValueKind == JsonValueKind.String && action.GetString() == UpdatePasswordAction)
            });
        }

        return accounts;
    }

    // Parcourt les événements de connexion depuis cette date, page par page (Keycloak donne les plus récents d'abord), et garde
    // ceux d'un code de secours. Au-delà de 50 pages, les plus anciens sont laissés, et le journal technique le dit.
    public async Task<List<KeycloakRecoveryCodeLogin>> FindRecoveryCodeLoginsAsync(DateTime since, CancellationToken cancellationToken = default)
    {
        var dateFrom = new DateTimeOffset(DateTime.SpecifyKind(since, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var logins = new List<KeycloakRecoveryCodeLogin>();

        for (var pageNumber = 0; ; pageNumber++)
        {
            if (pageNumber == MaximumEventPages)
            {
                logger.LogWarning("Plus de {NombreDePages} pages de connexions chez Keycloak : les plus anciennes ne sont pas lues.", MaximumEventPages);
                break;
            }

            var page = await GetJsonAsync(
                "/events?type=LOGIN&dateFrom=" + dateFrom.ToString(CultureInfo.InvariantCulture) + "&first=" + (pageNumber * PageSize) + "&max=" + PageSize,
                cancellationToken)
                ?? throw new KeycloakUnavailableException("Keycloak n'a pas donné ses événements de connexion.");

            foreach (var loginEvent in page.EnumerateArray())
            {
                if (loginEvent.TryGetProperty("details", out var details)
                    && ReadString(details, "credential_type") == RecoveryCodesCredential
                    && Guid.TryParse(ReadString(loginEvent, "userId"), out var subject)
                    && ReadMoment(loginEvent, "time") is DateTime at)
                {
                    logins.Add(new KeycloakRecoveryCodeLogin { Subject = subject, At = at });
                }
            }

            if (page.GetArrayLength() < PageSize)
            {
                break;
            }
        }

        return logins.OrderBy(login => login.At).ToList();
    }

    // Compte les événements de blocage, temporaire ou définitif, depuis cette date, page par page. Au-delà de 50 pages, le compte
    // s'arrête là, et le journal technique le dit.
    public async Task<int> CountLockoutsSinceAsync(DateTime since, CancellationToken cancellationToken = default)
    {
        var dateFrom = new DateTimeOffset(DateTime.SpecifyKind(since, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var count = 0;

        for (var pageNumber = 0; ; pageNumber++)
        {
            if (pageNumber == MaximumEventPages)
            {
                logger.LogWarning("Plus de {NombreDePages} pages de blocages chez Keycloak : les plus anciens ne sont pas comptés.", MaximumEventPages);
                return count;
            }

            var page = await GetJsonAsync(
                "/events?type=" + TemporaryLockoutEvent + "&type=" + PermanentLockoutEvent + "&dateFrom=" + dateFrom.ToString(CultureInfo.InvariantCulture)
                    + "&first=" + (pageNumber * PageSize) + "&max=" + PageSize,
                cancellationToken)
                ?? throw new KeycloakUnavailableException("Keycloak n'a pas donné ses événements de blocage.");

            if (page.ValueKind != JsonValueKind.Array)
            {
                throw new KeycloakUnavailableException("Keycloak a donné des événements de blocage illisibles.");
            }

            count = count + page.GetArrayLength();
            if (page.GetArrayLength() < PageSize)
            {
                return count;
            }
        }
    }

    // Libère le verrou du jeton (nom imposé par .NET).
    public void Dispose()
    {
        tokenLock.Dispose();
    }

    // Assemble l'état du compte à partir de ses trois lectures.
    private static KeycloakAccount ReadAccount(JsonElement user, JsonElement credentials, JsonElement lockout)
    {
        var types = credentials.EnumerateArray().Select(credential => ReadString(credential, "type")).ToList();
        var password = credentials.EnumerateArray().FirstOrDefault(credential => ReadString(credential, "type") == PasswordCredential);

        // Seule l'application d'authentification fait demander un second facteur à la connexion par mot de passe : des codes de
        // secours restés seuls n'y changent rien (keycloak/tests/test-realm.py le vérifie). Keycloak accepte plusieurs
        // applications : la double authentification date de la première. Une application sans date ne permet pas de dater
        // l'activation : l'administration reste alors fermée, plutôt que d'accepter une connexion peut-être plus ancienne.
        var appDates = credentials.EnumerateArray()
            .Where(credential => ReadString(credential, "type") == OtpCredential)
            .Select(credential => ReadMoment(credential, "createdDate"))
            .ToList();

        return new KeycloakAccount
        {
            Subject = Guid.Parse(ReadString(user, "id") ?? throw new KeycloakUnavailableException("Keycloak a donné un compte sans identifiant.")),
            Email = ReadString(user, "email"),
            IsEmailConfirmed = user.TryGetProperty("emailVerified", out var verified) && verified.ValueKind == JsonValueKind.True,
            IsLocked = lockout.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True,
            IsTwoFactorEnabled = types.Contains(OtpCredential),
            TwoFactorEnabledAt = appDates.Contains(null) ? null : appDates.Min(),
            PasswordSetAt = password.ValueKind == JsonValueKind.Object ? ReadMoment(password, "createdDate") : null,
            HasCredentials = types.Count > 0,
            CreatedAt = ReadMoment(user, "createdTimestamp") ?? DateTime.UnixEpoch
        };
    }

    // Garde les passkeys d'une liste de moyens de connexion, de la plus ancienne à la plus récente.
    private static List<KeycloakPasskey> ReadPasskeys(JsonElement credentials)
    {
        var passkeys = new List<KeycloakPasskey>();
        foreach (var credential in credentials.EnumerateArray())
        {
            if (ReadString(credential, "type") == PasskeyCredential && Guid.TryParse(ReadString(credential, "id"), out var passkeyId))
            {
                passkeys.Add(new KeycloakPasskey
                {
                    Id = passkeyId,
                    Label = ReadString(credential, "userLabel"),
                    CreatedAt = ReadMoment(credential, "createdDate") ?? DateTime.UnixEpoch
                });
            }
        }

        return passkeys.OrderBy(passkey => passkey.CreatedAt).ToList();
    }

    // Lit un texte de l'objet JSON, ou null s'il manque.
    private static string? ReadString(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    // Lit une date de Keycloak (millisecondes depuis 1970) en UTC, ou null si elle manque.
    private static DateTime? ReadMoment(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var milliseconds)
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime
            : null;
    }

    // Lit une réponse JSON de l'API d'administration. Renvoie null si la ressource n'existe pas (404).
    private async Task<JsonElement?> GetJsonAsync(string path, CancellationToken cancellationToken = default)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        EnsureSuccess(response, path);
        return await ReadJsonAsync(response, cancellationToken);
    }

    // Envoie une demande sans réponse à lire. Une ressource déjà absente (404) ne change rien.
    private async Task SendWithoutAnswerAsync(HttpMethod method, string path, CancellationToken cancellationToken = default)
    {
        using var response = await SendAdminAsync(method, path, cancellationToken);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            EnsureSuccess(response, path);
        }
    }

    // Envoie une demande à l'API d'administration avec le jeton du compte de service. Un 401 redemande un jeton, une seule fois.
    private async Task<HttpResponseMessage> SendAdminAsync(HttpMethod method, string path, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            var token = await GetAccessTokenAsync(attempt > 1, cancellationToken);
            using var request = new HttpRequestMessage(method, adminAddress + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await SendAsync(request, cancellationToken);

            if (response.StatusCode != HttpStatusCode.Unauthorized || attempt > 1)
            {
                return response;
            }

            response.Dispose();
        }
    }

    // Donne le jeton du compte de service, gardé jusqu'à 30 secondes avant sa fin, ou un nouveau si renew est vrai.
    private async Task<string> GetAccessTokenAsync(bool renew, CancellationToken cancellationToken = default)
    {
        await tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (!renew && accessToken != null && clock.GetUtcNow().UtcDateTime < accessTokenEndsAt)
            {
                return accessToken;
            }

            using var response = await SendFormAsync(tokenAddress, new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret
            },
            cancellationToken);
            EnsureSuccess(response, "jeton du compte de service");
            var answer = await ReadJsonAsync(response, cancellationToken);

            accessToken = ReadString(answer, "access_token")
                ?? throw new KeycloakUnavailableException("Keycloak n'a pas donné de jeton au compte de service.");
            var lifetime = answer.TryGetProperty("expires_in", out var expiresIn) && expiresIn.TryGetInt32(out var seconds) ? seconds : 60;
            accessTokenEndsAt = clock.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(lifetime) - TokenMargin;
            return accessToken;
        }
        finally
        {
            tokenLock.Release();
        }
    }

    // Referme la session ouverte par une vérification du mot de passe. Un échec n'est noté qu'au journal technique : la session
    // expirera d'elle-même.
    private async Task CloseSessionAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await SendFormAsync(logoutAddress, new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = refreshToken
            },
            cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Keycloak n'a pas refermé la session de la vérification du mot de passe (HTTP {Code}).", (int)response.StatusCode);
            }
        }
        catch (KeycloakUnavailableException exception)
        {
            logger.LogWarning(exception, "Keycloak n'a pas refermé la session de la vérification du mot de passe.");
        }
    }

    // Envoie un formulaire au point d'entrée des jetons de Keycloak.
    private async Task<HttpResponseMessage> SendFormAsync(Uri address, Dictionary<string, string> form, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(form) };
        return await SendAsync(request, cancellationToken);
    }

    // Envoie la requête. Une panne réseau ou un délai dépassé devient KeycloakUnavailableException ; l'abandon de la requête
    // par le client reste un abandon.
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        try
        {
            return await httpClient.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new KeycloakUnavailableException("Keycloak ne répond pas.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new KeycloakUnavailableException("Keycloak n'a pas répondu à temps.", exception);
        }
    }

    // Lit le corps JSON de la réponse.
    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
            return document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new KeycloakUnavailableException("Keycloak a donné une réponse illisible.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new KeycloakUnavailableException("Keycloak a donné une réponse trop longue ou coupée.", exception);
        }
    }

    // Lève KeycloakUnavailableException si Keycloak refuse ou échoue : le message dit seulement quoi et quel code.
    private static void EnsureSuccess(HttpResponseMessage response, string what)
    {
        if (!response.IsSuccessStatusCode)
        {
            // Seul le premier mot du chemin est gardé : jamais d'identifiant ni d'adresse e-mail dans le journal.
            var route = what.StartsWith('/') ? what.Split('?')[0].Split('/', 3)[1] : what;
            throw new KeycloakUnavailableException(
                "Keycloak a refusé « " + route + " » (HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + ").");
        }
    }
}
