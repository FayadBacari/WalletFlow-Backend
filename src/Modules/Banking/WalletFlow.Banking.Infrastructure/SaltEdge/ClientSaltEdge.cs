using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly.Timeout;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Banking.Infrastructure.SaltEdge;

// Couche anti-corruption vers Salt Edge v6 (ADR 0004) : traduit nos opérations en appels de l'API et ses
// réponses en types neutres. Une panne, une limite ou un refus inattendu devient ServiceExterneIndisponibleException.
public sealed class ClientSaltEdge(HttpClient http, IOptions<OptionsSaltEdge> options) : IFournisseurBancaire
{
    // Délai du client HTTP, au-delà du pipeline de résilience, qui fixe les vrais délais.
    public static readonly TimeSpan DelaiClient = TimeSpan.FromMinutes(3);

    private const int ParPage = 1000;
    private static readonly string[] Portees = ["accounts", "transactions"];

    // Résilience des appels à Salt Edge : une page de 1 000 transactions peut mettre longtemps à venir, d'où
    // 60 s par tentative et 150 s pour l'appel entier, reprises des lectures comprises ; jamais de reprise d'un POST.
    public static void Resilience(HttpStandardResilienceOptions options)
    {
        options.Retry.DisableForUnsafeHttpMethods();
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(60);
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(150);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(120);
    }

    // POST /customers.
    public async Task<string> CreerClientAsync(Guid identifiantExterne, CancellationToken annulation)
    {
        var reponse = await EnvoyerAsync<ClientCree>(HttpMethod.Post, "customers", new { data = new { identifier = identifiantExterne.ToString("D") } }, annulation);
        return Exiger(reponse).CustomerId;
    }

    // DELETE /customers/{id}.
    public Task SupprimerClientAsync(string idClient, CancellationToken annulation) =>
        EnvoyerAsync<object>(HttpMethod.Delete, "customers/" + Uri.EscapeDataString(idClient), null, annulation);

    // POST /connections/connect : consentement aux comptes et paiements, historique demandé, actualisation
    // automatique et catégorie du fournisseur (ADR 0004).
    public async Task<SessionConnexion> OuvrirConnexionAsync(string idClient, string? codeBanque, DateOnly historiqueDepuis, CancellationToken annulation)
    {
        var depuis = Date(historiqueDepuis);
        var corps = new
        {
            data = new
            {
                customer_id = idClient,
                consent = new { scopes = Portees, from_date = depuis },
                attempt = new { fetch_scopes = Portees, fetch_from_date = depuis, return_to = options.Value.AdresseRetour },
                provider = codeBanque is null ? null : new { code = codeBanque },
                categorization = "personal",
                automatic_refresh = true,
            },
        };
        var session = Exiger(await EnvoyerAsync<SessionCree>(HttpMethod.Post, "connections/connect", corps, annulation));
        return new SessionConnexion(new Uri(session.ConnectUrl), session.ExpiresAt);
    }

    // POST /connections/{id}/reconnect : nouveau consentement, paiements manquants depuis la date donnée.
    public async Task<SessionConnexion> RenouvelerConnexionAsync(string idConnexion, DateOnly historiqueDepuis, CancellationToken annulation)
    {
        var depuis = Date(historiqueDepuis);
        var corps = new
        {
            data = new
            {
                consent = new { scopes = Portees, from_date = depuis },
                attempt = new { fetch_scopes = Portees, fetch_from_date = depuis, return_to = options.Value.AdresseRetour },
                automatic_refresh = true,
            },
        };
        var session = Exiger(await EnvoyerAsync<SessionCree>(HttpMethod.Post, $"connections/{Uri.EscapeDataString(idConnexion)}/reconnect", corps, annulation));
        return new SessionConnexion(new Uri(session.ConnectUrl), session.ExpiresAt);
    }

    // POST /connections/{id}/background_refresh ; un refus (trop tôt) renvoie la date possible.
    public async Task<ResultatActualisation> ActualiserAsync(string idConnexion, CancellationToken annulation)
    {
        var corps = new { data = new { attempt = new { fetch_scopes = Portees }, automatic_refresh = true } };
        using var requete = Requete(HttpMethod.Post, $"connections/{Uri.EscapeDataString(idConnexion)}/background_refresh", corps);
        using var reponse = await ExecuterAsync(requete, annulation);
        if (reponse.IsSuccessStatusCode)
        {
            var connexion = await LireAsync<ConnexionSaltEdge>(reponse, annulation);
            return new ResultatActualisation(true, connexion?.NextRefreshPossibleAt);
        }

        if (reponse.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotAcceptable or HttpStatusCode.Conflict)
        {
            var actuelle = await LireConnexionAsync(idConnexion, annulation);
            return new ResultatActualisation(false, actuelle?.ActualisationPossibleLe);
        }

        throw Indisponible(reponse);
    }

    // GET /connections/{id}.
    public async Task<ConnexionFournisseur?> LireConnexionAsync(string idConnexion, CancellationToken annulation)
    {
        var c = await EnvoyerAsync<ConnexionSaltEdge>(HttpMethod.Get, "connections/" + Uri.EscapeDataString(idConnexion), null, annulation);
        if (c is null)
        {
            return null;
        }

        var tentative = c.LastAttempt;
        var echouee = tentative?.FailAt is { } echec && (tentative.SuccessAt is null || echec > tentative.SuccessAt);
        return new ConnexionFournisseur(
            c.Id,
            c.CustomerId,
            c.ProviderCode,
            c.ProviderName ?? c.ProviderCode,
            string.Equals(c.Status, "active", StringComparison.Ordinal),
            c.NextRefreshPossibleAt,
            c.LastConsentId,
            tentative?.Finished ?? false,
            echouee);
    }

    // GET /consents/{id}?connection_id=…
    public async Task<ConsentementFournisseur?> LireConsentementAsync(string idConsentement, string idConnexion, CancellationToken annulation)
    {
        var c = await EnvoyerAsync<ConsentementSaltEdge>(
            HttpMethod.Get,
            $"consents/{Uri.EscapeDataString(idConsentement)}?connection_id={Uri.EscapeDataString(idConnexion)}",
            null,
            annulation);
        return c is null ? null : new ConsentementFournisseur(string.Equals(c.Status, "active", StringComparison.Ordinal), c.ExpiresAt);
    }

    // GET /accounts?connection_id=…, toutes les pages.
    public async Task<IReadOnlyList<CompteFournisseur>> LireComptesAsync(string idConnexion, CancellationToken annulation)
    {
        var comptes = new List<CompteFournisseur>();
        await foreach (var c in PagesAsync<CompteSaltEdge>($"accounts?connection_id={Uri.EscapeDataString(idConnexion)}", null, annulation))
        {
            comptes.Add(new CompteFournisseur(c.Id, c.Name, c.Nature, c.CurrencyCode));
        }

        return comptes;
    }

    // GET /transactions?connection_id=…&account_id=…&pending=…&from_id=…, toutes les pages.
    public async IAsyncEnumerable<TransactionFournisseur> LireTransactionsAsync(
        string idConnexion,
        string idCompte,
        string? depuisIdentifiant,
        bool enAttente,
        [EnumeratorCancellation] CancellationToken annulation)
    {
        var chemin = $"transactions?connection_id={Uri.EscapeDataString(idConnexion)}&account_id={Uri.EscapeDataString(idCompte)}&pending={(enAttente ? "true" : "false")}";
        await foreach (var t in PagesAsync<TransactionSaltEdge>(chemin, depuisIdentifiant, annulation))
        {
            yield return new TransactionFournisseur(
                t.Id,
                string.Equals(t.Status, "pending", StringComparison.Ordinal),
                t.Duplicated,
                t.MadeOn,
                t.Amount,
                t.CurrencyCode,
                t.Description ?? string.Empty,
                t.Category,
                t.Extra?.MerchantId,
                t.Extra?.Mcc,
                t.Extra?.OriginalAmount,
                t.Extra?.OriginalCurrencyCode);
        }
    }

    // DELETE /connections/{id}.
    public Task SupprimerConnexionAsync(string idConnexion, CancellationToken annulation) =>
        EnvoyerAsync<object>(HttpMethod.Delete, "connections/" + Uri.EscapeDataString(idConnexion), null, annulation);

    // Parcourt une liste paginée par meta.next_id.
    private async IAsyncEnumerable<T> PagesAsync<T>(string chemin, string? depuis, [EnumeratorCancellation] CancellationToken annulation)
    {
        var suivant = depuis;
        var pages = 0;
        do
        {
            var adresse = chemin + "&per_page=" + ParPage.ToString(CultureInfo.InvariantCulture)
                + (suivant is null ? string.Empty : "&from_id=" + Uri.EscapeDataString(suivant));
            using var requete = Requete(HttpMethod.Get, adresse, null);
            using var reponse = await ExecuterAsync(requete, annulation);
            if (!reponse.IsSuccessStatusCode)
            {
                throw Indisponible(reponse);
            }

            var page = Exiger(await LireJsonAsync<Enveloppe<List<T>>>(reponse, annulation));
            foreach (var element in page.Data)
            {
                yield return element;
            }

            var prochain = page.Meta?.NextId;
            suivant = string.IsNullOrEmpty(prochain) || string.Equals(prochain, suivant, StringComparison.Ordinal) ? null : prochain;
            if (++pages > 10_000)
            {
                throw new ServiceExterneIndisponibleException("Pagination de Salt Edge sans fin.");
            }
        }
        while (suivant is not null);
    }

    // Envoie une requête ; 404 donne null (élément absent), toute autre erreur est une indisponibilité.
    private async Task<T?> EnvoyerAsync<T>(HttpMethod methode, string chemin, object? corps, CancellationToken annulation)
        where T : class
    {
        using var requete = Requete(methode, chemin, corps);
        using var reponse = await ExecuterAsync(requete, annulation);
        if (reponse.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!reponse.IsSuccessStatusCode)
        {
            throw Indisponible(reponse);
        }

        return methode == HttpMethod.Delete ? null : await LireAsync<T>(reponse, annulation);
    }

    // Requête JSON vers l'API.
    private HttpRequestMessage Requete(HttpMethod methode, string chemin, object? corps)
    {
        var requete = new HttpRequestMessage(methode, new Uri(new Uri(options.Value.AdresseApi), chemin));
        requete.Headers.Accept.ParseAdd("application/json");
        if (corps is not null)
        {
            requete.Content = JsonContent.Create(corps, options: ModelesSaltEdge.Json);
        }

        return requete;
    }

    // Exécute la requête ; réseau en panne ou délai dépassé : indisponible.
    private async Task<HttpResponseMessage> ExecuterAsync(HttpRequestMessage requete, CancellationToken annulation)
    {
        try
        {
            return await http.SendAsync(requete, annulation);
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException
            || (exception is TaskCanceledException && !annulation.IsCancellationRequested))
        {
            throw new ServiceExterneIndisponibleException("Salt Edge ne répond pas.", exception);
        }
    }

    // Contenu « data » d'une réponse.
    private static async Task<T?> LireAsync<T>(HttpResponseMessage reponse, CancellationToken annulation)
        where T : class =>
        (await LireJsonAsync<Enveloppe<T>>(reponse, annulation))?.Data;

    // Corps JSON d'une réponse ; illisible ou coupé en route : le fournisseur compte comme indisponible (RG-SYN-08).
    private static async Task<T?> LireJsonAsync<T>(HttpResponseMessage reponse, CancellationToken annulation)
        where T : class
    {
        try
        {
            return await reponse.Content.ReadFromJsonAsync<T>(ModelesSaltEdge.Json, annulation);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or HttpIOException or NotSupportedException
            || (exception is IOException && !annulation.IsCancellationRequested))
        {
            throw new ServiceExterneIndisponibleException("Réponse de Salt Edge illisible.", exception);
        }
    }

    // Réponse attendue ; absente, elle compte comme une indisponibilité du fournisseur.
    private static T Exiger<T>(T? reponse)
        where T : class =>
        reponse ?? throw new ServiceExterneIndisponibleException("Réponse de Salt Edge vide.");

    // Erreur de Salt Edge, sans son contenu (qui peut citer des données de l'utilisateur).
    private static ServiceExterneIndisponibleException Indisponible(HttpResponseMessage reponse) =>
        new($"Salt Edge a répondu {(int)reponse.StatusCode}.");

    // Date au format de l'API.
    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
