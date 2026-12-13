using System.Net;
using System.Net.Http.Json;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Socle;

// Journal de sécurité (§9) : refus de droits, limites et callbacks ignorés y figurent, l'utilisateur par son
// identifiant interne.
public sealed class JournalSecuriteTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Le_refus_d_une_suppression_sur_une_authentification_ancienne_est_journalise()
    {
        var sub = Guid.NewGuid().ToString();
        using var ancien = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, authentifieLe: DateTimeOffset.UtcNow.AddMinutes(-6)));
        using var refus = await ancien.DeleteAsync("/v1/me", _annulation);
        refus.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var idUtilisateur = await IdentifiantAsync(sub);
        var lignes = environnement.Api.JournalSecurite.Lignes(9006, "IdUtilisateur", idUtilisateur.ToString());
        lignes.Count.ShouldBe(1);
        lignes[0].Valeurs["Motif"].ShouldBe("authentification-trop-ancienne");
    }

    [Fact]
    public async Task Une_limite_refusee_par_la_base_est_journalisee_avec_l_identifiant_de_l_utilisateur()
    {
        var sub = Guid.NewGuid().ToString();
        using var client = await environnement.UtilisateurPretAsync(sub);
        var idUtilisateur = await IdentifiantAsync(sub);
        await environnement.ExecuterAsync(
            "INSERT INTO ledger.categorie (id_categorie, id_utilisateur, nom, couleur, cree_le) "
            + "SELECT gen_random_uuid(), $1, 'Catégorie ' || n, '#43A047', now() FROM generate_series(1, 100) AS n",
            idUtilisateur);

        using var refus = await client.PostAsJsonAsync("/v1/categories", new { nom = "Une de trop", couleur = "#43A047" }, _annulation);
        refus.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var lignes = environnement.Api.JournalSecurite.Lignes(9008, "IdUtilisateur", idUtilisateur.ToString());
        lignes.Count.ShouldBe(1);
        lignes[0].Valeurs["Limite"].ShouldBe("limite-categories");
    }

    [Fact]
    public async Task Un_callback_authentique_d_un_client_inconnu_est_ignore_et_journalise()
    {
        var idClient = "inconnu-" + Guid.NewGuid().ToString("N");
        var adresse = BanqueSimulee.AdresseCallbacks + "success";
        var (corps, signature) = environnement.SaltEdge.Callback(adresse, idClient, "999999");
        using var anonyme = environnement.Api.CreateClient();
        using var requete = new HttpRequestMessage(HttpMethod.Post, "/v1/salt-edge/callbacks/success")
        {
            Content = new StringContent(corps, System.Text.Encoding.UTF8, "application/json"),
        };
        requete.Headers.Add("Signature", signature);

        using var reponse = await anonyme.SendAsync(requete, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        environnement.Api.JournalSecurite.Lignes(9009, "IdClient", idClient).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Un_callback_trop_grand_est_refuse_et_journalise_comme_tel()
    {
        var avant = environnement.Api.JournalSecurite.Lignes(9007, "Motif", "corps trop grand").Count;
        using var anonyme = environnement.Api.CreateClient();
        using var requete = new HttpRequestMessage(HttpMethod.Post, "/v1/salt-edge/callbacks/notify")
        {
            Content = new StringContent(new string('a', (64 * 1024) + 1), System.Text.Encoding.UTF8, "application/json"),
        };
        requete.Headers.Add("Signature", "signature-quelconque");

        using var reponse = await anonyme.SendAsync(requete, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        environnement.Api.JournalSecurite.Lignes(9007, "Motif", "corps trop grand").Count.ShouldBe(avant + 1);
    }

    // Identifiant interne de l'utilisateur.
    private async Task<Guid> IdentifiantAsync(string sub) =>
        await environnement.ValeurAsync<Guid>("SELECT id_utilisateur FROM users.utilisateur WHERE sub_keycloak = $1", sub);
}
