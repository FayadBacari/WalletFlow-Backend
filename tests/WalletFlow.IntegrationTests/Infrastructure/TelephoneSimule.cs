using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.IdentityModel.Tokens;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Page où le navigateur s'arrête : une page de Keycloak, ou le retour vers l'application (contenu vide).
public sealed record PageKeycloak(Uri Adresse, string Contenu)
{
    // Code d'autorisation remis à l'application ; null tant que Keycloak demande encore quelque chose.
    public string? Code => Adresse.Scheme == "walletflow" ? HttpUtility.ParseQueryString(Adresse.Query)["code"] : null;

    // Erreur remise à l'application à la place du code.
    public string? Erreur => Adresse.Scheme == "walletflow" ? HttpUtility.ParseQueryString(Adresse.Query)["error"] : null;
}

// Jetons remis à l'application.
public sealed record JetonsKeycloak(string Acces, string Rafraichissement);

// L'application mobile et le navigateur qu'elle ouvre : suit les vraies pages de Keycloak (Authorization Code avec
// PKCE), remplit leurs formulaires et échange le code contre des jetons. Un téléphone neuf n'a aucune session.
// Les cookies sont gérés ici : Keycloak les marque « Secure » même sur http://localhost, où un navigateur les
// renvoie mais pas CookieContainer.
public sealed partial class TelephoneSimule : IDisposable
{
    public const string Retour = "walletflow://auth/callback";
    public const string Client = "walletflow-mobile";

    private const int RedirectionsMax = 10;

    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, CheckCertificateRevocationList = true });
    private readonly string _verificateur = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));
    private readonly string _autorite;

    // Téléphone qui s'adresse à un realm.
    public TelephoneSimule(string autorite) => _autorite = autorite;

    // Ferme les connexions.
    public void Dispose() => _http.Dispose();

    // Ouvre la page de connexion, ou celle d'inscription.
    public Task<PageKeycloak> OuvrirAsync(bool inscription = false, bool pkce = true, string retour = Retour)
    {
        var parametres = HttpUtility.ParseQueryString(string.Empty);
        parametres["client_id"] = Client;
        parametres["response_type"] = "code";
        parametres["scope"] = "openid";
        parametres["redirect_uri"] = retour;
        parametres["state"] = "etat";
        if (pkce)
        {
            parametres["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(_verificateur)));
            parametres["code_challenge_method"] = "S256";
        }

        if (inscription)
        {
            parametres["prompt"] = "create";
        }

        return AllerAsync(new Uri(_autorite + "/protocol/openid-connect/auth?" + parametres));
    }

    // Ouvre une adresse et suit les redirections, jusqu'à une page ou au retour dans l'application.
    public Task<PageKeycloak> AllerAsync(Uri adresse) => EnvoyerAsync(adresse, null);

    // Remplit et envoie le formulaire de la page.
    public Task<PageKeycloak> RemplirAsync(PageKeycloak page, params (string Nom, string Valeur)[] champs)
    {
        var action = Formulaire().Match(page.Contenu);
        return action.Success
            ? EnvoyerAsync(new Uri(WebUtility.HtmlDecode(action.Groups["action"].Value)), champs)
            : throw new InvalidOperationException("Aucun formulaire sur " + page.Adresse.AbsolutePath + ".");
    }

    // Se connecte avec une adresse et un mot de passe.
    public async Task<PageKeycloak> SeConnecterAsync(string adresse, string motDePasse) =>
        await RemplirAsync(await OuvrirAsync(), ("username", adresse), ("password", motDePasse));

    // Choisit le mot de passe du compte, après la confirmation de l'adresse.
    public Task<PageKeycloak> ChoisirMotDePasseAsync(PageKeycloak page, string motDePasse) =>
        RemplirAsync(page, ("password-new", motDePasse), ("password-confirm", motDePasse));

    // Échange le code d'autorisation contre des jetons.
    public async Task<JetonsKeycloak> EchangerAsync(PageKeycloak page)
    {
        var code = page.Code ?? throw new InvalidOperationException("Keycloak n'a pas remis de code : " + page.Adresse.AbsolutePath);
        var (statut, reponse) = await DemanderJetonsAsync(
            Client,
            ("grant_type", "authorization_code"),
            ("code", code),
            ("redirect_uri", Retour),
            ("code_verifier", _verificateur));
        return statut == HttpStatusCode.OK ? Lire(reponse) : throw new InvalidOperationException("Échange refusé : " + reponse);
    }

    // Demande de nouveaux jetons avec un jeton de rafraîchissement.
    public Task<(HttpStatusCode Statut, JsonElement Reponse)> RafraichirAsync(string jeton) =>
        DemanderJetonsAsync(Client, ("grant_type", "refresh_token"), ("refresh_token", jeton));

    // Appelle le point de jetons du realm au nom d'un client.
    public async Task<(HttpStatusCode Statut, JsonElement Reponse)> DemanderJetonsAsync(string client, params (string Nom, string Valeur)[] champs)
    {
        using var formulaire = Encoder([("client_id", client), .. champs]);
        using var reponse = await _http.PostAsync(new Uri(_autorite + "/protocol/openid-connect/token"), formulaire);
        return (reponse.StatusCode, await reponse.Content.ReadFromJsonAsync<JsonElement>());
    }

    // Jetons d'une réponse acceptée.
    public static JetonsKeycloak Lire(JsonElement reponse) =>
        new(reponse.GetProperty("access_token").GetString()!, reponse.GetProperty("refresh_token").GetString()!);

    // Envoie une requête de navigateur (POST si des champs sont donnés) et suit les redirections.
    private async Task<PageKeycloak> EnvoyerAsync(Uri adresse, (string Nom, string Valeur)[]? champs)
    {
        for (var i = 0; i < RedirectionsMax; i++)
        {
            if (adresse.Scheme == "walletflow")
            {
                return new PageKeycloak(adresse, string.Empty);
            }

            using var requete = new HttpRequestMessage(champs is null ? HttpMethod.Get : HttpMethod.Post, adresse);
            requete.Content = champs is null ? null : Encoder(champs);
            if (_cookies.Count > 0)
            {
                requete.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => c.Key + "=" + c.Value)));
            }

            using var reponse = await _http.SendAsync(requete);
            GarderCookies(reponse);
            if (reponse.Headers.Location is not { } suite)
            {
                return new PageKeycloak(adresse, WebUtility.HtmlDecode(await reponse.Content.ReadAsStringAsync()));
            }

            adresse = new Uri(adresse, suite);
            champs = null;
        }

        throw new InvalidOperationException("Trop de redirections, dernière adresse : " + adresse.AbsolutePath);
    }

    // Champs d'un formulaire encodés pour l'envoi.
    private static FormUrlEncodedContent Encoder(IEnumerable<(string Nom, string Valeur)> champs) =>
        new(champs.Select(c => KeyValuePair.Create(c.Nom, c.Valeur)));

    // Garde les cookies reçus ; un cookie vide ou expiré est effacé.
    private void GarderCookies(HttpResponseMessage reponse)
    {
        if (!reponse.Headers.TryGetValues("Set-Cookie", out var recus))
        {
            return;
        }

        foreach (var cookie in recus)
        {
            var paire = cookie.Split(';', 2)[0].Split('=', 2);
            if (paire[1].Length == 0 || cookie.Contains("Max-Age=0", StringComparison.OrdinalIgnoreCase))
            {
                _cookies.Remove(paire[0]);
            }
            else
            {
                _cookies[paire[0]] = paire[1];
            }
        }
    }

    // Adresse d'envoi du premier formulaire d'une page.
    [GeneratedRegex("<form id=\"[^\"]+\"[^>]*?action=\"(?<action>[^\"]+)\"", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex Formulaire();
}
