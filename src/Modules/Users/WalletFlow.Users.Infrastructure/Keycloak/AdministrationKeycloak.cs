using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using WalletFlow.Users.Application.Ports;

namespace WalletFlow.Users.Infrastructure.Keycloak;

// Suppression d'un compte Keycloak par son API d'administration, avec le client de service (RG-RGPD-02).
public sealed class AdministrationKeycloak(HttpClient http, IOptions<OptionsKeycloak> options) : IAdministrationIdentites
{
    // Supprime le compte ; 404 (déjà supprimé) est un succès, pour que la suppression puisse être reprise.
    public async Task SupprimerCompteAsync(string subKeycloak, CancellationToken annulation)
    {
        if (!Guid.TryParse(subKeycloak, out var idKeycloak))
        {
            throw new InvalidOperationException("Identifiant Keycloak inattendu.");
        }

        var reglages = options.Value;
        var jeton = await ObtenirJetonAsync(reglages, annulation);
        using var requete = new HttpRequestMessage(
            HttpMethod.Delete,
            new Uri(reglages.UrlAdministration() + "/users/" + idKeycloak.ToString("D")));
        requete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
        using var reponse = await http.SendAsync(requete, annulation);
        if (reponse.StatusCode != HttpStatusCode.NotFound)
        {
            reponse.EnsureSuccessStatusCode();
        }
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

    private sealed record ReponseJeton([property: JsonPropertyName("access_token")] string JetonAcces);
}
