using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Shouldly;

namespace WalletFlow.IntegrationTests.Infrastructure;

// Parcours bancaire de bout en bout pour les tests : utilisateur, client chez le faux Salt Edge,
// connexion terminée par un callback signé, synchronisations suivantes.
public sealed class BanqueSimulee(EnvironnementTests environnement)
{
    public const string AdresseCallbacks = "https://api.walletflow.test/v1/salt-edge/callbacks/";

    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    public FauxSaltEdge SaltEdge => environnement.SaltEdge;

    // Utilisateur prêt dont le client chez le fournisseur est créé par une première ouverture de connexion.
    public async Task<(HttpClient Client, string Sub, string IdClient)> UtilisateurAvecClientAsync(string? sub = null)
    {
        sub ??= Guid.NewGuid().ToString();
        var client = await environnement.UtilisateurPretAsync(sub);
        using var reponse = await client.PostAsJsonAsync("/v1/connexions", new { codeBanque = "revolut_fr" }, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reponse.Content.ReadFromJsonAsync<JsonElement>(_annulation)).GetProperty("url").GetString()!.ShouldStartWith("https://www.saltedge.com/connect");
        var idClient = await environnement.ValeurAsync<string>(
            "SELECT b.identifiant_fournisseur FROM banking.client_bancaire b JOIN users.utilisateur u USING (id_utilisateur) WHERE u.sub_keycloak = $1",
            sub);
        return (client, sub, idClient!);
    }

    // Termine une connexion chez le fournisseur, l'annonce par un callback et attend sa première synchronisation.
    public async Task<ConnexionFausse> ConnecterAsync(string idClient, Action<ConnexionFausse> remplir, string codeBanque = "revolut_fr")
    {
        var distante = SaltEdge.TerminerConnexion(idClient, codeBanque, "Banque " + codeBanque);
        remplir(distante);
        using (var reponse = await CallbackAsync("success", idClient, distante.Id))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await AttendreSynchroAsync(distante.Id);
        return distante;
    }

    // Rejoue un callback de succès et attend la synchronisation suivante.
    public async Task SynchroniserAsync(ConnexionFausse distante)
    {
        const string Sql = "SELECT derniere_synchro_le FROM banking.connexion WHERE identifiant_fournisseur = $1";
        var avant = await environnement.ValeurAsync<DateTime>(Sql, distante.Id);
        using (var reponse = await CallbackAsync("success", distante.IdClient, distante.Id))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(async () => await environnement.ValeurAsync<DateTime>(Sql, distante.Id) > avant, description: "nouvelle synchronisation");
    }

    // Attend la fin de la synchronisation d'une connexion du fournisseur.
    public Task AttendreSynchroAsync(string idFournisseur) =>
        Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<bool>(
                "SELECT EXISTS (SELECT 1 FROM banking.connexion WHERE identifiant_fournisseur = $1 AND derniere_synchro_le IS NOT NULL)",
                idFournisseur),
            description: "synchronisation de " + idFournisseur);

    // Envoie un callback signé par la clé de Salt Edge.
    public Task<HttpResponseMessage> CallbackAsync(string type, string idClient, string? idConnexion, DateTimeOffset? envoyeLe = null, string? signeVers = null)
    {
        var (corps, signature) = SaltEdge.Callback(AdresseCallbacks + (signeVers ?? type), idClient, idConnexion, envoyeLe);
        return EnvoyerAsync(type, corps, signature);
    }

    // Envoie un corps de callback brut.
    public async Task<HttpResponseMessage> EnvoyerAsync(string type, string corps, string? signature)
    {
        using var anonyme = environnement.Api.CreateClient();
        using var requete = new HttpRequestMessage(HttpMethod.Post, "/v1/salt-edge/callbacks/" + type)
        {
            Content = new StringContent(corps, Encoding.UTF8, "application/json"),
        };
        if (signature is not null)
        {
            requete.Headers.Add("Signature", signature);
        }

        return await anonyme.SendAsync(requete, _annulation);
    }

    // Identifiant interne d'un utilisateur.
    public async Task<Guid> IdUtilisateurAsync(string sub) =>
        await environnement.ValeurAsync<Guid>("SELECT id_utilisateur FROM users.utilisateur WHERE sub_keycloak = $1", sub);

    // Identifiant interne du compte du fournisseur.
    public async Task<Guid> IdCompteAsync(string idCompteFournisseur) =>
        await environnement.ValeurAsync<Guid>("SELECT id_compte FROM banking.compte WHERE identifiant_fournisseur = $1", idCompteFournisseur);

    // Date du jour à Paris.
    public static DateOnly AujourdhuiParis() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris")));
}
