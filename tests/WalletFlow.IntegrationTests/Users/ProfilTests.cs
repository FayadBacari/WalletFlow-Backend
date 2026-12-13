using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Users;

// Profil créé à la première requête, CGU, préférences, jetons hostiles, suppression du compte.
public sealed class ProfilTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sans_jeton_la_route_repond_401()
    {
        using var client = environnement.Api.CreateClient();
        using var reponse = await client.GetAsync("/v1/me", _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Premiere_requete_cree_le_profil_avec_alertes_email_actives()
    {
        var sub = Guid.NewGuid().ToString();
        using var client = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, "nouveau@exemple.fr"));

        using var reponse = await client.GetAsync("/v1/me", _annulation);

        reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var profil = await reponse.Content.ReadFromJsonAsync<JsonElement>(Outils.Json, _annulation);
        profil.GetProperty("email").GetString().ShouldBe("nouveau@exemple.fr");
        profil.GetProperty("cguAJour").GetBoolean().ShouldBeFalse();
        profil.GetProperty("alertesEmail").GetBoolean().ShouldBeTrue();
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE sub_keycloak = $1", sub)).ShouldBe(1);
    }

    [Fact]
    public async Task Les_routes_metier_exigent_les_cgu_en_vigueur()
    {
        using var client = environnement.Api.ClientPour(environnement.Jetons.Creer(Guid.NewGuid().ToString()));

        using var avant = await client.PutAsJsonAsync("/v1/me/preferences", new { alertesEmail = false }, _annulation);
        avant.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await avant.CodeErreurAsync()).ShouldBe("cgu-a-accepter");

        using var perimee = await client.PostAsJsonAsync("/v1/me/cgu", new { version = "2025-01" }, _annulation);
        perimee.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await perimee.CodeErreurAsync()).ShouldBe("version-cgu-perimee");

        using var acceptation = await client.PostAsJsonAsync("/v1/me/cgu", new { version = "2026-12" }, _annulation);
        acceptation.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var apres = await client.PutAsJsonAsync("/v1/me/preferences", new { alertesEmail = false }, _annulation);
        apres.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var profil = await client.GetFromJsonAsync<JsonElement>("/v1/me", Outils.Json, _annulation);
        profil.GetProperty("alertesEmail").GetBoolean().ShouldBeFalse();
        profil.GetProperty("versionCguAcceptee").GetString().ShouldBe("2026-12");
    }

    [Fact]
    public async Task Une_adresse_non_confirmee_est_refusee()
    {
        using var client = environnement.Api.ClientPour(environnement.Jetons.Creer(Guid.NewGuid().ToString(), emailVerifie: false));
        using var reponse = await client.GetAsync("/v1/me", _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reponse.CodeErreurAsync()).ShouldBe("email-non-verifie");
    }

    [Fact]
    public async Task La_copie_de_l_adresse_suit_le_jeton()
    {
        var sub = Guid.NewGuid().ToString();
        using (var avant = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, "ancienne@exemple.fr")))
        {
            (await avant.GetAsync("/v1/me", _annulation)).EnsureSuccessStatusCode();
        }

        using var apres = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, "nouvelle@exemple.fr"));
        (await apres.GetAsync("/v1/me", _annulation)).EnsureSuccessStatusCode();
        (await environnement.ValeurAsync<string>("SELECT email FROM users.utilisateur WHERE sub_keycloak = $1", sub)).ShouldBe("nouvelle@exemple.fr");
    }

    [Fact]
    public async Task Des_premieres_requetes_simultanees_ne_creent_qu_un_profil()
    {
        for (var essai = 0; essai < 5; essai++)
        {
            var sub = Guid.NewGuid().ToString();
            var jeton = environnement.Jetons.Creer(sub);
            var depart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var requetes = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
            {
                using var client = environnement.Api.ClientPour(jeton);
                await depart.Task;
                using var reponse = await client.GetAsync("/v1/me", _annulation);
                return reponse.StatusCode;
            }, _annulation)).ToList();
            await Task.Delay(50, _annulation);
            depart.SetResult();

            var statuts = await Task.WhenAll(requetes);

            statuts.ShouldAllBe(s => s == HttpStatusCode.OK);
            (await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE sub_keycloak = $1", sub)).ShouldBe(1);
        }
    }

    [Theory]
    [InlineData("non-signe")]
    [InlineData("corps-modifie")]
    [InlineData("autre-cle-meme-kid")]
    [InlineData("autre-emetteur")]
    [InlineData("autre-audience")]
    [InlineData("autre-client")]
    [InlineData("sans-client")]
    [InlineData("expire")]
    [InlineData("hmac")]
    [InlineData("rs512-bonne-cle")]
    [InlineData("pas-un-jeton")]
    public async Task Un_jeton_hostile_est_refuse(string cas)
    {
        var sub = Guid.NewGuid().ToString();
        var jetons = environnement.Jetons;
        var jeton = cas switch
        {
            "non-signe" => EmetteurJetons.NonSigne(sub),
            "corps-modifie" => Modifier(jetons.Creer(sub), sub),
            "autre-cle-meme-kid" => jetons.Creer(sub, cle: new RsaSecurityKey(RSA.Create(2048)) { KeyId = jetons.Cle.KeyId }),
            "autre-emetteur" => jetons.Creer(sub, emetteur: "https://pirate.test/realms/walletflow"),
            "autre-audience" => jetons.Creer(sub, audience: "autre-api"),
            "autre-client" => jetons.Creer(sub, client: "walletflow-api-admin"),
            "sans-client" => jetons.Creer(sub, client: null),
            "expire" => jetons.Creer(sub, expireLe: DateTime.UtcNow.AddMinutes(-2)),
            "hmac" => jetons.Creer(sub, cle: new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(64)), algorithme: SecurityAlgorithms.HmacSha256),
            "rs512-bonne-cle" => jetons.Creer(sub, algorithme: SecurityAlgorithms.RsaSha512),
            _ => "pas-un-jeton",
        };
        using var client = environnement.Api.ClientPour(jeton);

        using var reponse = await client.GetAsync("/v1/me", _annulation);

        reponse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE sub_keycloak = $1", sub)).ShouldBe(0);
    }

    [Fact]
    public async Task La_tolerance_d_horloge_est_de_30_secondes_au_plus()
    {
        // Jeton expiré depuis 25 secondes : accepté grâce à la tolérance d'horloge de 30 secondes au plus (§3).
        var sub = Guid.NewGuid().ToString();
        using var tolere = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, expireLe: DateTime.UtcNow.AddSeconds(-25)));
        (await tolere.GetAsync("/v1/me", _annulation)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var refuse = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, expireLe: DateTime.UtcNow.AddSeconds(-40)));
        (await refuse.GetAsync("/v1/me", _annulation)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Suppression_refusee_si_authentification_ancienne_puis_acceptee_et_menee_au_bout()
    {
        var sub = Guid.NewGuid().ToString();
        using (var ancien = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, authentifieLe: DateTimeOffset.UtcNow.AddMinutes(-6))))
        {
            using var refus = await ancien.DeleteAsync("/v1/me", _annulation);
            refus.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await refus.CodeErreurAsync()).ShouldBe("authentification-trop-ancienne");
        }

        using var recent = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, authentifieLe: DateTimeOffset.UtcNow.AddSeconds(-30)));
        using var acceptation = await recent.DeleteAsync("/v1/me", _annulation);
        acceptation.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE sub_keycloak = $1", sub) == 0,
            description: "profil supprimé");
        environnement.Api.Identites.Supprimes.ShouldContain(sub);
    }

    // Remplace le sujet dans le corps du jeton sans refaire la signature.
    private static string Modifier(string jeton, string sub)
    {
        var parties = jeton.Split('.');
        var corps = Base64UrlEncoder.Decode(parties[1]).Replace(sub, Guid.NewGuid().ToString(), StringComparison.Ordinal);
        return parties[0] + "." + Base64UrlEncoder.Encode(corps) + "." + parties[2];
    }
}
