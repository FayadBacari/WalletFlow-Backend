using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Faux Salt Edge v6 avec état, branché comme transport du client HTTP de l'API : clients, connexions,
// consentements, comptes et paiements, pagination par from_id inclusif et meta.next_id comme l'API réelle.
// Il refuse toute requête sans App-id ni Secret et note chaque requête reçue. Il signe aussi les callbacks.
public sealed class FauxSaltEdge : HttpMessageHandler
{
    private readonly Lock _verrou = new();
    private readonly Dictionary<string, string> _clients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ConnexionFausse> _connexions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ConsentementFaux> _consentements = new(StringComparer.Ordinal);
    private readonly RSA _cleCallbacks = RSA.Create(2048);
    private readonly ConcurrentDictionary<string, PauseFausse> _pauses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PauseFausse> _pausesLecture = new(StringComparer.Ordinal);
    private long _suivant = 100_000;

    public ConcurrentQueue<RequeteRecue> Requetes { get; } = new();

    public ConcurrentQueue<string> ClientsCrees { get; } = new();

    public ConcurrentQueue<string> ClientsSupprimes { get; } = new();

    // Clé publique des callbacks, au format PEM, à configurer dans l'API.
    public string ClePubliquePem => _cleCallbacks.ExportSubjectPublicKeyInfoPem();

    // Suspend les lectures de paiements d'une connexion jusqu'à la reprise : la synchronisation qui les lit
    // reste arrêtée en plein appel au fournisseur.
    public PauseFausse Suspendre(string idConnexion) => _pauses[idConnexion] = new PauseFausse();

    // Suspend les lectures de la connexion elle-même jusqu'à la reprise : la synchronisation reste arrêtée à son
    // premier appel au fournisseur, la connexion locale déjà chargée.
    public PauseFausse SuspendreLecture(string idConnexion) => _pausesLecture[idConnexion] = new PauseFausse();

    // Identifiant numérique suivant, en texte comme dans l'API.
    public string NouvelId() => Interlocked.Increment(ref _suivant).ToString(CultureInfo.InvariantCulture);

    // Simule la fin réussie de l'écran du fournisseur : connexion active, consentement et comptes.
    public ConnexionFausse TerminerConnexion(string idClient, string codeBanque, string nomBanque, DateTimeOffset? finConsentement = null)
    {
        var connexion = new ConnexionFausse(NouvelId(), idClient, codeBanque, nomBanque) { IdConsentement = NouvelId() };
        lock (_verrou)
        {
            _connexions[connexion.Id] = connexion;
            _consentements[connexion.IdConsentement] = new ConsentementFaux { ExpireLe = finConsentement ?? DateTimeOffset.UtcNow.AddDays(180) };
        }

        return connexion;
    }

    // Consentement d'une connexion.
    public ConsentementFaux Consentement(ConnexionFausse connexion)
    {
        lock (_verrou)
        {
            return _consentements[connexion.IdConsentement!];
        }
    }

    // Vrai si la connexion existe encore chez le fournisseur.
    public bool Existe(string idConnexion)
    {
        lock (_verrou)
        {
            return _connexions.ContainsKey(idConnexion);
        }
    }

    // Vrai si le client existe encore chez le fournisseur.
    public bool ClientExiste(string idClient)
    {
        lock (_verrou)
        {
            return _clients.ContainsKey(idClient);
        }
    }

    // Requêtes reçues dont le chemin commence par le préfixe donné.
    public IReadOnlyList<RequeteRecue> RequetesVers(string methode, string prefixe) =>
        Requetes.Where(r => r.Methode == methode && r.Chemin.StartsWith(prefixe, StringComparison.Ordinal)).ToList();

    // Corps et signature d'un callback, signé comme Salt Edge : RSA-SHA256("adresse|corps").
    public (string Corps, string Signature) Callback(string adresse, string idClient, string? idConnexion, DateTimeOffset? envoyeLe = null)
    {
        var corps = new JsonObject
        {
            ["data"] = new JsonObject { ["connection_id"] = idConnexion, ["customer_id"] = idClient, ["custom_fields"] = new JsonObject(), ["stage"] = "finish" },
            ["meta"] = new JsonObject { ["version"] = "6", ["time"] = (envoyeLe ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture) },
        }.ToJsonString();
        return (corps, Signer(adresse + "|" + corps));
    }

    // Signature avec la clé des callbacks.
    public string Signer(string texte) =>
        Convert.ToBase64String(_cleCallbacks.SignData(Encoding.UTF8.GetBytes(texte), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

    // Répond à une requête de l'API.
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var corps = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var uri = request.RequestUri!;
        var chemin = uri.AbsolutePath[(uri.AbsolutePath.IndexOf("/api/v6/", StringComparison.Ordinal) + 8)..];
        Requetes.Enqueue(new RequeteRecue(request.Method.Method, chemin + uri.Query, corps));
        if (!request.Headers.TryGetValues("App-id", out var app) || app.Single() != "app-id-test"
            || !request.Headers.TryGetValues("Secret", out var secret) || secret.Single() != "secret-test")
        {
            return Reponse(HttpStatusCode.Unauthorized, Erreur("Unauthorized"));
        }

        var segments = chemin.Split('/');
        var requete = HttpUtility.ParseQueryString(uri.Query);
        var pause = (request.Method.Method, segments) switch
        {
            ("GET", ["transactions"]) => _pauses.GetValueOrDefault(requete["connection_id"] ?? string.Empty),
            ("GET", ["connections", var id]) => _pausesLecture.GetValueOrDefault(id),
            _ => null,
        };
        if (pause is not null)
        {
            pause.Atteinte.TrySetResult();
            await pause.Reprise.Task.WaitAsync(cancellationToken);
        }

        lock (_verrou)
        {
            return (request.Method.Method, segments) switch
            {
                ("POST", ["customers"]) => CreerClient(corps!),
                ("DELETE", ["customers", var id]) => SupprimerClient(id),
                ("POST", ["connections", "connect"]) => Session(JsonNode.Parse(corps!)!["data"]!["customer_id"]!.GetValue<string>()),
                ("POST", ["connections", var id, "reconnect"]) => _connexions.TryGetValue(id, out var c) ? Session(c.IdClient) : Absent(),
                ("POST", ["connections", var id, "background_refresh"]) => Actualiser(id),
                ("GET", ["connections", var id]) => LireConnexion(id),
                ("DELETE", ["connections", var id]) => _connexions.Remove(id) ? Reponse(HttpStatusCode.OK, new { data = new { id, removed = true } }) : Absent(),
                ("GET", ["consents", var id]) => LireConsentement(id, requete["connection_id"]),
                ("GET", ["accounts"]) => LireComptes(requete),
                ("GET", ["transactions"]) => LireTransactions(requete),
                _ => Reponse(HttpStatusCode.NotFound, Erreur("RouteNotFound")),
            };
        }
    }

    // Libère la clé des callbacks.
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cleCallbacks.Dispose();
        }

        base.Dispose(disposing);
    }

    // POST /customers ; un identifiant déjà pris est refusé comme par l'API.
    private HttpResponseMessage CreerClient(string corps)
    {
        var identifiant = JsonNode.Parse(corps)!["data"]!["identifier"]!.GetValue<string>();
        if (_clients.ContainsValue(identifiant))
        {
            return Reponse(HttpStatusCode.Conflict, Erreur("DuplicatedCustomer"));
        }

        var id = NouvelId();
        _clients[id] = identifiant;
        ClientsCrees.Enqueue(id);
        return Reponse(HttpStatusCode.OK, new { data = new { customer_id = id, identifier = identifiant } });
    }

    // DELETE /customers/{id} : supprime aussi ses connexions.
    private HttpResponseMessage SupprimerClient(string id)
    {
        if (!_clients.Remove(id))
        {
            return Absent();
        }

        ClientsSupprimes.Enqueue(id);
        foreach (var connexion in _connexions.Values.Where(c => c.IdClient == id).ToList())
        {
            _connexions.Remove(connexion.Id);
        }

        return Reponse(HttpStatusCode.OK, new { data = new { customer_id = id, deleted = true } });
    }

    // Session de l'écran du fournisseur.
    private HttpResponseMessage Session(string idClient) =>
        _clients.ContainsKey(idClient)
            ? Reponse(HttpStatusCode.OK, new { data = new { connect_url = "https://www.saltedge.com/connect?token=" + NouvelId(), expires_at = DateTimeOffset.UtcNow.AddMinutes(60), customer_id = idClient } })
            : Absent();

    // POST /connections/{id}/background_refresh : refusé avant la date permise.
    private HttpResponseMessage Actualiser(string id)
    {
        if (!_connexions.TryGetValue(id, out var connexion))
        {
            return Absent();
        }

        if (connexion.ActualisationPossibleLe > DateTimeOffset.UtcNow)
        {
            return Reponse(HttpStatusCode.NotAcceptable, Erreur("ConnectionCannotBeRefreshed"));
        }

        connexion.Actualisations++;
        connexion.ActualisationPossibleLe = DateTimeOffset.UtcNow.AddHours(1);
        return Reponse(HttpStatusCode.OK, new { data = Json(connexion) });
    }

    // GET /connections/{id}.
    private HttpResponseMessage LireConnexion(string id)
    {
        if (!_connexions.TryGetValue(id, out var connexion))
        {
            return Absent();
        }

        return connexion.PanneLecture
            ? Reponse(HttpStatusCode.Unauthorized, Erreur("ClientDisabled"))
            : Reponse(HttpStatusCode.OK, new { data = Json(connexion) });
    }

    // GET /consents/{id}?connection_id=… (connection_id obligatoire).
    private HttpResponseMessage LireConsentement(string id, string? idConnexion)
    {
        if (idConnexion is null)
        {
            return Reponse(HttpStatusCode.BadRequest, Erreur("WrongRequestFormat"));
        }

        return _consentements.TryGetValue(id, out var c) && _connexions.TryGetValue(idConnexion, out var connexion) && connexion.IdConsentement == id
            ? Reponse(HttpStatusCode.OK, new { data = new { id, status = c.Statut, expires_at = AuDixiemeDeMicroseconde(c.ExpireLe), connection_id = idConnexion } })
            : Absent();
    }

    // Date avec des fractions de microseconde, comme DateTimeOffset.UtcNow sous Linux, que la base ne garde pas.
    // Sous macOS, l'horloge s'arrête à la microseconde : sans cela, les tests n'y verraient pas l'écart.
    private static DateTimeOffset? AuDixiemeDeMicroseconde(DateTimeOffset? date) =>
        date?.AddTicks(7 - (date.Value.Ticks % 10));

    // GET /accounts?connection_id=…
    private HttpResponseMessage LireComptes(System.Collections.Specialized.NameValueCollection requete)
    {
        if (!_connexions.TryGetValue(requete["connection_id"] ?? string.Empty, out var connexion))
        {
            return Absent();
        }

        var comptes = connexion.Comptes.Select(c => (c.Id, Json: (object)new
        {
            id = c.Id,
            connection_id = connexion.Id,
            name = c.Nom,
            nature = c.Nature,
            currency_code = c.Devise,
            balance = 1234.56m,
            extra = new { iban = "FR7630006000011234567890189", account_name = c.Nom, holder_name = "Jean Dupont" },
        }));
        return Page(comptes, requete);
    }

    // GET /transactions?connection_id=…&account_id=…&pending=…
    private HttpResponseMessage LireTransactions(System.Collections.Specialized.NameValueCollection requete)
    {
        if (!_connexions.TryGetValue(requete["connection_id"] ?? string.Empty, out var connexion))
        {
            return Absent();
        }

        var enAttente = string.Equals(requete["pending"], "true", StringComparison.Ordinal);
        var transactions = connexion.Transactions
            .Where(t => t.IdCompte == requete["account_id"] && t.EnAttente == enAttente)
            .Select(t => (t.Id, Json: (object)new
            {
                id = t.Id,
                account_id = t.IdCompte,
                duplicated = t.Doublon,
                mode = "normal",
                status = t.EnAttente ? "pending" : "posted",
                made_on = t.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                amount = t.Montant,
                currency_code = t.Devise,
                description = t.Libelle,
                category = t.Categorie,
                extra = new { merchant_id = t.Marchand, mcc = t.Mcc, original_amount = t.MontantOrigine, original_currency_code = t.DeviseOrigine, payee = "Jean Dupont" },
            }));
        return Page(transactions, requete);
    }

    // Page triée par identifiant numérique, à partir de from_id inclus.
    private static HttpResponseMessage Page(IEnumerable<(string Id, object Json)> elements, System.Collections.Specialized.NameValueCollection requete)
    {
        var parPage = int.Parse(requete["per_page"] ?? "1000", CultureInfo.InvariantCulture);
        var depuis = requete["from_id"] is { } f ? long.Parse(f, CultureInfo.InvariantCulture) : long.MinValue;
        var tries = elements.Where(e => long.Parse(e.Id, CultureInfo.InvariantCulture) >= depuis).OrderBy(e => long.Parse(e.Id, CultureInfo.InvariantCulture)).ToList();
        var page = tries.Take(parPage).Select(e => e.Json).ToList();
        var suivant = tries.Count > parPage ? tries[parPage].Id : null;
        return Reponse(HttpStatusCode.OK, new { data = page, meta = new { next_id = suivant, next_page = suivant is null ? null : "/next" } });
    }

    // Connexion au format de l'API, avec les champs sensibles que l'API ne doit jamais garder.
    private static object Json(ConnexionFausse c) => new
    {
        id = c.Id,
        customer_id = c.IdClient,
        provider_code = c.CodeBanque,
        provider_name = c.NomBanque,
        country_code = "FR",
        status = c.Statut,
        automatic_refresh = true,
        next_refresh_possible_at = c.ActualisationPossibleLe,
        last_consent_id = c.IdConsentement,
        holder_info = new { names = new[] { "Jean Dupont" }, emails = new[] { "jean@example.test" } },
        last_attempt = new { finished = c.Terminee, success_at = c.ReussieLe, fail_at = c.EchoueeLe, fail_error_class = c.EchoueeLe is null ? null : "InvalidCredentials" },
    };

    // Réponse JSON.
    private static HttpResponseMessage Reponse(HttpStatusCode code, object contenu) =>
        new(code) { Content = new StringContent(JsonSerializer.Serialize(contenu), Encoding.UTF8, "application/json") };

    // Élément absent.
    private static HttpResponseMessage Absent() => Reponse(HttpStatusCode.NotFound, Erreur("NotFound"));

    // Erreur au format de l'API.
    private static object Erreur(string classe) => new { error = new { @class = classe, message = classe } };
}

// Transport du client HTTP de l'API : confie les requêtes au faux fournisseur partagé sans jamais le libérer
// (la fabrique de clients HTTP libère ses transports régulièrement).
public sealed class TransportSaltEdge(FauxSaltEdge faux) : HttpMessageHandler
{
    private readonly HttpMessageInvoker _invocateur = new(faux, disposeHandler: false);

    // Transmet la requête.
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _invocateur.SendAsync(request, cancellationToken);

    // Libère l'invocateur, pas le faux fournisseur.
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _invocateur.Dispose();
        }

        base.Dispose(disposing);
    }
}

// Requête reçue par le faux fournisseur.
public sealed record RequeteRecue(string Methode, string Chemin, string? Corps);

// Pause des lectures d'une connexion chez le faux fournisseur : atteinte quand une lecture attend, levée par la
// reprise.
public sealed class PauseFausse
{
    public TaskCompletionSource Atteinte { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Reprise { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

// Consentement du faux fournisseur.
public sealed class ConsentementFaux
{
    public string Statut { get; set; } = "active";

    public DateTimeOffset? ExpireLe { get; set; }
}

// Connexion du faux fournisseur.
public sealed class ConnexionFausse(string id, string idClient, string codeBanque, string nomBanque)
{
    public string Id { get; } = id;

    public string IdClient { get; } = idClient;

    public string CodeBanque { get; } = codeBanque;

    public string NomBanque { get; } = nomBanque;

    public string Statut { get; set; } = "active";

    public string? IdConsentement { get; set; }

    public bool Terminee { get; set; } = true;

    public DateTimeOffset? ReussieLe { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? EchoueeLe { get; set; }

    public DateTimeOffset? ActualisationPossibleLe { get; set; }

    public bool PanneLecture { get; set; }

    public int Actualisations { get; set; }

    public IList<CompteFaux> Comptes { get; } = [];

    public TransactionsFausses Transactions { get; } = new();
}

// Compte du faux fournisseur.
public sealed record CompteFaux(string Id, string Nom, string Nature, string Devise);

// Paiement du faux fournisseur.
public sealed record TransactionFausse(
    string Id,
    string IdCompte,
    DateOnly Date,
    decimal Montant,
    string Devise = "EUR",
    string Libelle = "CARTE X1234 CARREFOUR",
    bool EnAttente = false,
    bool Doublon = false,
    string? Categorie = "food_and_groceries",
    string? Marchand = null,
    string? Mcc = null,
    decimal? MontantOrigine = null,
    string? DeviseOrigine = null);

// Paiements d'une fausse connexion : ajout, retrait et lecture depuis plusieurs fils.
public sealed class TransactionsFausses : IEnumerable<TransactionFausse>
{
    private readonly List<TransactionFausse> _liste = [];
    private readonly Lock _verrou = new();

    // Ajoute un paiement.
    public void Add(TransactionFausse transaction)
    {
        lock (_verrou)
        {
            _liste.Add(transaction);
        }
    }

    // Retire un paiement, comme une attente qui disparaît chez la banque.
    public void Retirer(string id)
    {
        lock (_verrou)
        {
            _liste.RemoveAll(t => string.Equals(t.Id, id, StringComparison.Ordinal));
        }
    }

    // Copie des paiements.
    public IEnumerator<TransactionFausse> GetEnumerator()
    {
        lock (_verrou)
        {
            return _liste.ToList().GetEnumerator();
        }
    }

    // Copie des paiements.
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
