using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Users;

// Inscription, connexion et suppression d'un compte dans un vrai Keycloak, avec le realm versionné : ce que les
// jetons de test ne prouvent pas. Lancés par keycloak/tester-comptes.sh ; ignorés sans Keycloak.
public sealed class ComptesKeycloakTests : IClassFixture<EnvironnementKeycloak>
{
    private const string Verification = "Vérification du courriel";
    private const string ConnexionRefusee = "Nom d'utilisateur ou mot de passe invalide.";

    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly EnvironnementKeycloak _keycloak;

    // Ignore les tests quand aucun Keycloak n'est donné.
    public ComptesKeycloakTests(EnvironnementKeycloak keycloak)
    {
        Assert.SkipUnless(EnvironnementKeycloak.Disponible, "Aucun Keycloak (WALLETFLOW_TESTS_KEYCLOAK) : voir keycloak/tester-comptes.sh.");
        _keycloak = keycloak;
    }

    [Fact]
    public async Task L_inscription_exige_l_adresse_confirmee_puis_un_mot_de_passe_et_ouvre_le_profil()
    {
        var adresse = EnvironnementKeycloak.NouvelleAdresse();
        using var telephone = _keycloak.Telephone();

        var attente = await telephone.RemplirAsync(await telephone.OuvrirAsync(inscription: true), ("email", adresse));
        attente.Code.ShouldBeNull();
        attente.Contenu.ShouldContain(Verification);

        await Outils.AttendreAsync(() => Task.FromResult(_keycloak.Courriels.Pour(adresse).Count == 1), description: "e-mail de confirmation");
        var courriel = _keycloak.Courriels.Pour(adresse)[0];
        courriel.Subject.ShouldBe(Verification);

        var choix = await telephone.AllerAsync(EnvironnementKeycloak.LienDe(courriel));
        choix.Code.ShouldBeNull();
        var jetons = await telephone.EchangerAsync(await telephone.ChoisirMotDePasseAsync(choix, EnvironnementKeycloak.NouveauMotDePasse()));

        using var client = _keycloak.Tests.Api.ClientPour(jetons.Acces);
        var profil = await client.GetFromJsonAsync<JsonElement>("/v1/me", Outils.Json, _annulation);
        profil.GetProperty("email").GetString().ShouldBe(adresse);
        profil.GetProperty("cguAJour").GetBoolean().ShouldBeFalse();
        (await ProfilsAsync(Sub(jetons))).ShouldBe(1);
    }

    [Fact]
    public async Task Un_mot_de_passe_non_conforme_est_refuse_a_l_inscription()
    {
        var adresse = EnvironnementKeycloak.NouvelleAdresse();
        using var telephone = _keycloak.Telephone();
        var page = await telephone.AllerAsync(await _keycloak.DemanderInscriptionAsync(telephone, adresse));

        foreach (var (motDePasse, raison) in new[]
                 {
                     ("onze-lettre", "longueur minimale de 12"),
                     (new string('x', 129), "longueur maximale de 128"),
                     (adresse, "ne doit pas être identique"),
                 })
        {
            page = await telephone.ChoisirMotDePasseAsync(page, motDePasse);
            page.Code.ShouldBeNull();
            page.Contenu.ShouldContain(raison);
        }

        (await telephone.ChoisirMotDePasseAsync(page, "douze-lettre")).Code.ShouldNotBeNull();
    }

    [Fact]
    public async Task Le_compte_se_reconnecte_sur_un_autre_telephone_et_retrouve_son_profil()
    {
        var (adresse, motDePasse) = (EnvironnementKeycloak.NouvelleAdresse(), EnvironnementKeycloak.NouveauMotDePasse());
        using var premier = _keycloak.Telephone();
        var inscription = await _keycloak.InscrireAsync(premier, adresse, motDePasse);
        (await LireProfilAsync(inscription)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var second = _keycloak.Telephone();
        var refus = await second.SeConnecterAsync(adresse, motDePasse + "x");
        refus.Code.ShouldBeNull();
        refus.Contenu.ShouldContain(ConnexionRefusee);

        var reconnexion = await second.EchangerAsync(await second.SeConnecterAsync(adresse, motDePasse));
        Sub(reconnexion).ShouldBe(Sub(inscription));
        (await LireProfilAsync(reconnexion)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ProfilsAsync(Sub(reconnexion))).ShouldBe(1);
    }

    [Fact]
    public async Task Cinq_echecs_de_suite_bloquent_le_compte_meme_avec_le_bon_mot_de_passe()
    {
        var (adresse, motDePasse) = (EnvironnementKeycloak.NouvelleAdresse(), EnvironnementKeycloak.NouveauMotDePasse());
        using (var telephone = _keycloak.Telephone())
        {
            await _keycloak.InscrireAsync(telephone, adresse, motDePasse);
        }

        // Une connexion réussie remet le compte à zéro : quatre échecs ne bloquent pas.
        await EchouerAsync(adresse, 4);
        (await ConnexionNeuveAsync(adresse, motDePasse)).Code.ShouldNotBeNull();

        await EchouerAsync(adresse, 5);
        var bloquee = await ConnexionNeuveAsync(adresse, motDePasse);
        bloquee.Code.ShouldBeNull();
        bloquee.Contenu.ShouldContain(ConnexionRefusee);
    }

    [Fact]
    public async Task L_application_ne_peut_pas_contourner_PKCE_ni_la_page_de_connexion()
    {
        var (adresse, motDePasse) = (EnvironnementKeycloak.NouvelleAdresse(), EnvironnementKeycloak.NouveauMotDePasse());
        using var telephone = _keycloak.Telephone();
        await _keycloak.InscrireAsync(telephone, adresse, motDePasse);

        (await telephone.OuvrirAsync(pkce: false)).Erreur.ShouldBe("invalid_request");
        var ailleurs = await telephone.OuvrirAsync(retour: "walletflow://auth/ailleurs");
        ailleurs.Adresse.Scheme.ShouldBe("http");
        ailleurs.Contenu.ShouldContain("redirect_uri");

        // Code intercepté par une autre application : sans le vérificateur d'origine, il ne vaut rien.
        using var victime = _keycloak.Telephone();
        using var voleur = _keycloak.Telephone();
        var interceptee = await victime.SeConnecterAsync(adresse, motDePasse);
        (await Should.ThrowAsync<InvalidOperationException>(() => voleur.EchangerAsync(interceptee))).Message.ShouldContain("invalid_grant");

        var (statut, reponse) = await telephone.DemanderJetonsAsync(
            TelephoneSimule.Client,
            ("grant_type", "password"),
            ("username", adresse),
            ("password", motDePasse));
        statut.ShouldBe(HttpStatusCode.BadRequest);
        reponse.GetProperty("error").GetString().ShouldBe("unauthorized_client");
    }

    [Fact]
    public async Task Un_rafraichissement_garde_l_heure_de_connexion_et_un_jeton_rejoue_ferme_la_session()
    {
        using var telephone = _keycloak.Telephone();
        var premiers = await _keycloak.InscrireAsync(telephone, EnvironnementKeycloak.NouvelleAdresse(), EnvironnementKeycloak.NouveauMotDePasse());

        // La suppression du compte exige une connexion récente (auth_time) : un rafraîchissement n'en est pas une.
        await Task.Delay(TimeSpan.FromSeconds(1.5), _annulation);
        var (statut, reponse) = await telephone.RafraichirAsync(premiers.Rafraichissement);
        statut.ShouldBe(HttpStatusCode.OK);
        var suivants = TelephoneSimule.Lire(reponse);
        Revendication(suivants, "iat").ShouldNotBe(Revendication(premiers, "iat"));
        Revendication(suivants, "auth_time").ShouldBe(Revendication(premiers, "auth_time"));
        (await LireProfilAsync(suivants)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await telephone.RafraichirAsync(premiers.Rafraichissement)).Statut.ShouldBe(HttpStatusCode.BadRequest);
        (await telephone.RafraichirAsync(suivants.Rafraichissement)).Statut.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Le_jeton_du_client_d_administration_n_ouvre_pas_l_API()
    {
        using var telephone = _keycloak.Telephone();
        var (statut, reponse) = await telephone.DemanderJetonsAsync(
            "walletflow-api-admin",
            ("grant_type", "client_credentials"),
            ("client_secret", _keycloak.Keycloak.SecretAdministration));
        statut.ShouldBe(HttpStatusCode.OK);

        using var client = _keycloak.Tests.Api.ClientPour(reponse.GetProperty("access_token").GetString()!);
        using var refus = await client.GetAsync("/v1/me", _annulation);
        refus.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task La_suppression_efface_le_compte_Keycloak_ferme_ses_sessions_et_libere_l_adresse()
    {
        var (adresse, motDePasse) = (EnvironnementKeycloak.NouvelleAdresse(), EnvironnementKeycloak.NouveauMotDePasse());
        using var telephone = _keycloak.Telephone();
        var jetons = await _keycloak.InscrireAsync(telephone, adresse, motDePasse);

        await SupprimerAsync(jetons);

        (await telephone.RafraichirAsync(jetons.Rafraichissement)).Statut.ShouldBe(HttpStatusCode.BadRequest);
        var refus = await ConnexionNeuveAsync(adresse, motDePasse);
        refus.Code.ShouldBeNull();
        refus.Contenu.ShouldContain(ConnexionRefusee);

        // La même personne peut revenir : c'est un nouveau compte, sans rien de l'ancien.
        using var retour = _keycloak.Telephone();
        var nouveaux = await _keycloak.InscrireAsync(retour, adresse, motDePasse);
        Sub(nouveaux).ShouldNotBe(Sub(jetons));
        (await LireProfilAsync(nouveaux)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ProfilsAsync(Sub(jetons))).ShouldBe(0);
    }

    [Fact]
    public async Task Un_jeton_encore_valide_ne_recree_pas_le_profil_d_un_compte_supprime()
    {
        using var telephone = _keycloak.Telephone();
        var jetons = await _keycloak.InscrireAsync(telephone, EnvironnementKeycloak.NouvelleAdresse(), EnvironnementKeycloak.NouveauMotDePasse());
        await SupprimerAsync(jetons);

        using var refus = await LireProfilAsync(jetons);
        refus.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await refus.CodeErreurAsync()).ShouldBe("compte-supprime");
        (await ProfilsAsync(Sub(jetons))).ShouldBe(0);
    }

    // Supprime le compte par l'API et attend que tout soit effacé.
    private async Task SupprimerAsync(JetonsKeycloak jetons)
    {
        using var client = _keycloak.Tests.Api.ClientPour(jetons.Acces);
        using var reponse = await client.DeleteAsync("/v1/me", _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Outils.AttendreAsync(async () => await ProfilsAsync(Sub(jetons)) == 0, description: "profil supprimé");
    }

    // Lit le profil avec un jeton d'accès.
    private async Task<HttpResponseMessage> LireProfilAsync(JetonsKeycloak jetons)
    {
        using var client = _keycloak.Tests.Api.ClientPour(jetons.Acces);
        return await client.GetAsync("/v1/me", _annulation);
    }

    // Connexion sur un téléphone sans session.
    private async Task<PageKeycloak> ConnexionNeuveAsync(string adresse, string motDePasse)
    {
        using var telephone = _keycloak.Telephone();
        return await telephone.SeConnecterAsync(adresse, motDePasse);
    }

    // Échecs de connexion espacés de plus d'une seconde : plus rapprochés, Keycloak bloque une minute dès le deuxième
    // (quickLoginCheckMilliSeconds), et le test ne dirait rien de la règle des 5 échecs.
    private async Task EchouerAsync(string adresse, int fois)
    {
        for (var i = 0; i < fois; i++)
        {
            (await ConnexionNeuveAsync(adresse, "mauvais-mot-de-passe")).Contenu.ShouldContain(ConnexionRefusee);
            await Task.Delay(TimeSpan.FromSeconds(1.2), _annulation);
        }
    }

    // Nombre de profils de l'application pour un compte Keycloak.
    private async Task<long> ProfilsAsync(string sub) =>
        await _keycloak.Tests.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE sub_keycloak = $1", sub);

    // Compte Keycloak désigné par le jeton d'accès.
    private static string Sub(JetonsKeycloak jetons) => Revendication(jetons, "sub");

    // Revendication du jeton d'accès.
    private static string Revendication(JetonsKeycloak jetons, string nom) => new JsonWebToken(jetons.Acces).GetClaim(nom).Value;
}
