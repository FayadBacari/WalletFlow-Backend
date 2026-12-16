using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Users.Application.Ports;

namespace WalletFlow.Users.Infrastructure.Keycloak;

// Existence et suppression d'un compte Keycloak par son API d'administration, avec le client de service
// (RG-RGPD-02).
public sealed partial class AdministrationKeycloak(
    HttpClient http,
    IOptions<OptionsKeycloak> options,
    ILogger<AdministrationKeycloak> logger) : IAdministrationIdentites
{
    // Vrai si le compte existe. Tout ce qui n'est ni « trouvé » ni « introuvable » est une panne, jamais une
    // absence : un secret erroné ne doit pas faire passer tous les comptes pour supprimés.
    public async Task<bool> CompteExisteAsync(string subKeycloak, CancellationToken annulation)
    {
        if (!Guid.TryParse(subKeycloak, out var idKeycloak))
        {
            return false;
        }

        try
        {
            using var reponse = await EnvoyerAsync(HttpMethod.Get, idKeycloak, annulation);
            if (reponse.StatusCode == HttpStatusCode.NotFound)
            {
                return false;
            }

            reponse.EnsureSuccessStatusCode();
            return true;
        }
        catch (Exception exception) when (!annulation.IsCancellationRequested)
        {
            LectureImpossible(logger, exception);
            throw new ServiceExterneIndisponibleException("Keycloak ne répond pas comme prévu.", exception);
        }
    }

    // Supprime le compte ; 404 (déjà supprimé) est un succès, pour que la suppression puisse être reprise.
    public async Task SupprimerCompteAsync(string subKeycloak, CancellationToken annulation)
    {
        if (!Guid.TryParse(subKeycloak, out var idKeycloak))
        {
            throw new InvalidOperationException("Identifiant Keycloak inattendu.");
        }

        using var reponse = await EnvoyerAsync(HttpMethod.Delete, idKeycloak, annulation);
        if (reponse.StatusCode != HttpStatusCode.NotFound)
        {
            reponse.EnsureSuccessStatusCode();
        }
    }

    // Requête sur un compte, avec un jeton neuf du client de service.
    private async Task<HttpResponseMessage> EnvoyerAsync(HttpMethod methode, Guid idKeycloak, CancellationToken annulation)
    {
        var reglages = options.Value;
        var jeton = await ObtenirJetonAsync(reglages, annulation);
        using var requete = new HttpRequestMessage(methode, new Uri(reglages.UrlAdministration() + "/users/" + idKeycloak.ToString("D")));
        requete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
        return await http.SendAsync(requete, annulation);
    }

    // Jeton du client de service (client credentials).
    private async Task<string> ObtenirJetonAsync(OptionsKeycloak reglages, CancellationToken annulation)
    {
        if (string.IsNullOrEmpty(reglages.ClientAdministration) || string.IsNullOrEmpty(reglages.SecretAdministration))
        {
            throw new InvalidOperationException("Le client d'administration Keycloak n'est pas configuré.");
        }

        using var formulaire = new FormUrlEncodedContent(
        [
            new("grant_type", "client_credentials"),
            new("client_id", reglages.ClientAdministration),
            new("client_secret", reglages.SecretAdministration),
        ]);
        using var reponse = await http.PostAsync(
            new Uri(reglages.Autorite.TrimEnd('/') + "/protocol/openid-connect/token"),
            formulaire,
            annulation);
        reponse.EnsureSuccessStatusCode();
        var contenu = await reponse.Content.ReadFromJsonAsync<ReponseJeton>(annulation);
        return contenu?.JetonAcces ?? throw new InvalidOperationException("Réponse de Keycloak sans jeton.");
    }

    [LoggerMessage(EventId = 2001, Level = LogLevel.Error, Message = "Keycloak ne dit pas si un compte existe : aucun nouveau profil ne peut être créé.")]
    private static partial void LectureImpossible(ILogger logger, Exception exception);

    private sealed record ReponseJeton([property: JsonPropertyName("access_token")] string JetonAcces);
}
