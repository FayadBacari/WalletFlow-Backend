using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Shouldly;
using WalletFlow.Api.Socle;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Socle;

// Limites de débit : par utilisateur pour les appels authentifiés, quelle que soit l'adresse IP partagée ; par
// client réel derrière le proxy pour les appels anonymes ; à part pour les callbacks et chaque opération coûteuse.
public sealed class LimitesDebitTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Des_utilisateurs_derriere_la_meme_adresse_ne_se_bloquent_pas_entre_eux()
    {
        var clients = new List<HttpClient>();
        for (var i = 0; i < 40; i++)
        {
            clients.Add(await environnement.UtilisateurPretAsync());
        }

        var statuts = await Task.WhenAll(clients.SelectMany(c => Enumerable.Range(0, 9).Select(async _ =>
        {
            using var reponse = await c.GetAsync("/v1/categories", _annulation);
            return reponse.StatusCode;
        })));
        statuts.Length.ShouldBe(360);
        statuts.ShouldAllBe(s => s == HttpStatusCode.OK);
        clients.ForEach(c => c.Dispose());
    }

    [Fact]
    public async Task Un_utilisateur_trop_rapide_est_limite_sans_gener_les_autres()
    {
        using var rapide = await environnement.UtilisateurPretAsync();
        using var autre = await environnement.UtilisateurPretAsync();
        var statuts = await Task.WhenAll(Enumerable.Range(0, 150).Select(async _ =>
        {
            using var reponse = await rapide.GetAsync("/v1/categories", _annulation);
            return reponse.StatusCode;
        }));
        statuts.ShouldContain(HttpStatusCode.TooManyRequests);
        (await autre.GetAsync("/v1/categories", _annulation)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Un_refus_de_debit_est_journalise_une_fois_par_minute_avec_l_identifiant_de_l_utilisateur()
    {
        var sub = Guid.NewGuid().ToString();
        using var rapide = await environnement.UtilisateurPretAsync(sub);
        var idUtilisateur = await environnement.ValeurAsync<Guid>("SELECT id_utilisateur FROM users.utilisateur WHERE sub_keycloak = $1", sub);
        var statuts = await Task.WhenAll(Enumerable.Range(0, 150).Select(async _ =>
        {
            using var reponse = await rapide.GetAsync("/v1/categories", _annulation);
            return reponse.StatusCode;
        }));

        statuts.Count(s => s == HttpStatusCode.TooManyRequests).ShouldBeGreaterThan(1);
        var lignes = environnement.Api.JournalSecurite.Lignes(9008, "IdUtilisateur", idUtilisateur.ToString());
        lignes.Count.ShouldBe(1);
        lignes[0].Valeurs["Limite"].ShouldBe("débit");
    }

    [Fact]
    public async Task Des_refus_simultanes_d_un_meme_client_ne_donnent_qu_une_ligne_de_journal()
    {
        var sub = Guid.NewGuid().ToString();
        using var client = await environnement.UtilisateurPretAsync(sub);
        var idUtilisateur = await environnement.ValeurAsync<Guid>("SELECT id_utilisateur FROM users.utilisateur WHERE sub_keycloak = $1", sub);
        var journal = environnement.Api.Services.GetRequiredService<JournalRefusDebit>();
        using var depart = new ManualResetEventSlim();
        var refus = Enumerable.Range(0, 16).Select(_ => Task.Run(
            async () =>
            {
                var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", sub)], "essai")) };
                depart.Wait(_annulation);
                await journal.NoterAsync(http, _annulation);
            },
            _annulation)).ToList();
        depart.Set();
        await Task.WhenAll(refus);

        environnement.Api.JournalSecurite.Lignes(9008, "IdUtilisateur", idUtilisateur.ToString()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Les_operations_couteuses_sont_comptees_chacune_a_part()
    {
        using var client = await environnement.UtilisateurPretAsync();
        for (var i = 0; i < 10; i++)
        {
            using var export = await client.GetAsync("/v1/me/export", _annulation);
            export.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var onzieme = await client.GetAsync("/v1/me/export", _annulation))
        {
            onzieme.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        }

        using var ouverture = await client.PostAsJsonAsync("/v1/connexions", new { codeBanque = "revolut_fr" }, _annulation);
        ouverture.StatusCode.ShouldNotBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Les_callbacks_de_Salt_Edge_ne_consomment_pas_la_limite_des_appels_anonymes()
    {
        using var anonyme = environnement.Api.CreateClient();
        var statuts = await Task.WhenAll(Enumerable.Range(0, 400).Select(async _ =>
        {
            using var reponse = await anonyme.PostAsync("/v1/salt-edge/callbacks/success", new StringContent("{}"), _annulation);
            return reponse.StatusCode;
        }));

        statuts.ShouldAllBe(s => s == HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Derriere_le_proxy_chaque_client_anonyme_a_son_propre_compteur()
    {
        var statuts = await Task.WhenAll(Enumerable.Range(0, 400).Select(_ => AnonymeAsync("10.1.2.3", "203.0.113.7")));
        statuts.ShouldContain(StatusCodes.Status429TooManyRequests);

        (await AnonymeAsync("10.1.2.3", "203.0.113.8")).ShouldBe(StatusCodes.Status401Unauthorized);

        // Un appelant hors des réseaux de confiance ne choisit pas son adresse : X-Forwarded-For est ignoré.
        (await AnonymeAsync("192.0.2.1", "203.0.113.7")).ShouldBe(StatusCodes.Status401Unauthorized);
        environnement.Api.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value.KnownIPNetworks
            .ShouldContain(System.Net.IPNetwork.Parse("10.0.0.0/8"));
    }

    [Fact]
    public void Une_adresse_ou_un_reseau_de_proxy_illisible_arrete_le_demarrage()
    {
        Should.Throw<InvalidOperationException>(() => Mandataires.Lire(Configuration(("Proxy:Adresses:0", "pas-une-adresse"))));
        Should.Throw<InvalidOperationException>(() => Mandataires.Lire(Configuration(("Proxy:Reseaux:0", "10.0.0.0/33"))));

        var production = new HostingEnvironment { EnvironmentName = "Production" };
        Should.Throw<InvalidOperationException>(() => Mandataires.Verifier(Configuration(), production));
        Mandataires.Verifier(Configuration(("Proxy:Reseaux:0", "172.16.0.0/12")), production);
        Mandataires.Verifier(Configuration(), new HostingEnvironment { EnvironmentName = "Development" });
    }

    // Statut d'un appel anonyme reçu de « proxy » pour le client « client ».
    private async Task<int> AnonymeAsync(string proxy, string client)
    {
        var contexte = await environnement.Api.Server.SendAsync(
            c =>
            {
                c.Request.Method = HttpMethods.Get;
                c.Request.Host = new HostString("localhost");
                c.Request.Path = "/v1/categories";
                c.Request.Headers["X-Forwarded-For"] = client;
                c.Connection.RemoteIpAddress = IPAddress.Parse(proxy);
            },
            _annulation);
        return contexte.Response.StatusCode;
    }

    // Configuration faite des seules valeurs données.
    private static IConfiguration Configuration(params (string Cle, string Valeur)[] valeurs) =>
        new ConfigurationBuilder().AddInMemoryCollection(valeurs.Select(v => new KeyValuePair<string, string?>(v.Cle, v.Valeur))).Build();
}
