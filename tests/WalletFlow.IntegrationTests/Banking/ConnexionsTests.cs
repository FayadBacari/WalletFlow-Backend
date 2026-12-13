using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using WalletFlow.Banking.Application;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Banking;

// Connexions bancaires de bout en bout : API réelle, base réelle, faux Salt Edge avec état.
// Les tests de cette classe s'exécutent l'un après l'autre (ils comptent les clients créés chez le fournisseur).
public sealed class ConnexionsTests(EnvironnementTests environnement)
{
    private const string AdresseCallbacks = BanqueSimulee.AdresseCallbacks;
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly BanqueSimulee _banque = new(environnement);

    private FauxSaltEdge SaltEdge => environnement.SaltEdge;

    [Fact]
    public async Task Ouvrir_une_connexion_cree_un_client_opaque_et_demande_le_bon_consentement()
    {
        var (client, sub, idClient) = await _banque.UtilisateurAvecClientAsync();
        var externe = await environnement.ValeurAsync<Guid>("SELECT identifiant_externe FROM banking.client_bancaire WHERE identifiant_fournisseur = $1", idClient);
        var idUtilisateur = await _banque.IdUtilisateurAsync(sub);
        externe.ShouldNotBe(idUtilisateur);
        var creation = SaltEdge.RequetesVers("POST", "customers").Single(r => r.Corps!.Contains(externe.ToString("D"), StringComparison.Ordinal));
        creation.Corps!.ShouldNotContain(sub);
        creation.Corps!.ShouldNotContain("@");

        var connect = JsonNode.Parse(SaltEdge.RequetesVers("POST", "connections/connect").Last(r => r.Corps!.Contains(idClient, StringComparison.Ordinal)).Corps!)!["data"]!;
        connect["consent"]!["scopes"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["accounts", "transactions"]);
        connect["consent"]!["from_date"]!.GetValue<string>().ShouldBe(BanqueSimulee.AujourdhuiParis().AddMonths(-24).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        connect["attempt"]!["return_to"]!.GetValue<string>().ShouldBe("walletflow://banque/retour");
        connect["provider"]!["code"]!.GetValue<string>().ShouldBe("revolut_fr");
        connect["categorization"]!.GetValue<string>().ShouldBe("personal");

        using var deuxieme = await client.PostAsJsonAsync("/v1/connexions", new { codeBanque = "boursorama_fr" }, _annulation);
        deuxieme.StatusCode.ShouldBe(HttpStatusCode.OK);
        SaltEdge.RequetesVers("POST", "customers").Count(r => r.Corps!.Contains(externe.ToString("D"), StringComparison.Ordinal)).ShouldBe(1);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.client_bancaire WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(1);
    }

    [Theory]
    [InlineData("Revolut")]
    [InlineData("revolut-fr")]
    [InlineData("revolut_fr'; --")]
    public async Task Un_code_de_banque_invalide_est_refuse_sans_appeler_le_fournisseur(string code)
    {
        var sub = Guid.NewGuid().ToString();
        using var client = await environnement.UtilisateurPretAsync(sub);
        using var reponse = await client.PostAsJsonAsync("/v1/connexions", new { codeBanque = code }, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Le faux fournisseur sert en même temps les autres classes de tests : seules comptent les requêtes de cet
        // utilisateur. Sans client chez le fournisseur, aucune connexion n'a pu y être demandée.
        (await environnement.ValeurAsync<long>(
            "SELECT count(*) FROM banking.client_bancaire b JOIN users.utilisateur u USING (id_utilisateur) WHERE u.sub_keycloak = $1",
            sub)).ShouldBe(0);
        SaltEdge.RequetesVers("POST", "connections/connect")
            .Where(r => JsonNode.Parse(r.Corps!)!["data"]!["provider"]!["code"]!.GetValue<string>() == code)
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task Des_ouvertures_simultanees_ne_creent_qu_un_client_et_suppriment_les_orphelins()
    {
        var sub = Guid.NewGuid().ToString();
        using var client = await environnement.UtilisateurPretAsync(sub);
        var crees = SaltEdge.ClientsCrees.Count;
        var depart = new TaskCompletionSource();
        var envois = Enumerable.Range(0, 8).Select(_ => Task.Run(
            async () =>
            {
                await depart.Task;
                using var reponse = await client.PostAsJsonAsync("/v1/connexions", new { codeBanque = "revolut_fr" }, _annulation);
                return reponse.StatusCode;
            },
            _annulation)).ToList();
        depart.SetResult();
        (await Task.WhenAll(envois)).ShouldAllBe(code => code == HttpStatusCode.OK);

        var idUtilisateur = await _banque.IdUtilisateurAsync(sub);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.client_bancaire WHERE id_utilisateur = $1", idUtilisateur)).ShouldBe(1);
        var garde = await environnement.ValeurAsync<string>("SELECT identifiant_fournisseur FROM banking.client_bancaire WHERE id_utilisateur = $1", idUtilisateur);
        SaltEdge.ClientExiste(garde!).ShouldBeTrue();

        // Le faux fournisseur est partagé par les tests qui tournent en même temps : parmi les clients créés depuis
        // le départ, chacun doit finir gardé par un utilisateur ou supprimé, jamais orphelin.
        var fenetre = SaltEdge.ClientsCrees.Skip(crees).ToList();
        fenetre.ShouldContain(garde!);
        await Outils.AttendreAsync(
            async () =>
            {
                foreach (var id in fenetre)
                {
                    var tenu = await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.client_bancaire WHERE identifiant_fournisseur = $1", id) == 1;
                    if (tenu != SaltEdge.ClientExiste(id))
                    {
                        return false;
                    }
                }

                return true;
            },
            description: "aucun client orphelin chez le fournisseur");
    }

    [Fact]
    public async Task Un_callback_signe_importe_la_connexion_ses_comptes_et_ses_paiements()
    {
        var (client, _, idClient) = await _banque.UtilisateurAvecClientAsync();
        var (distante, ids) = ConnexionRevolut(idClient);

        using (var reponse = await _banque.CallbackAsync("success", idClient, distante.Id))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await _banque.AttendreSynchroAsync(distante.Id);
        var connexions = await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation);
        var connexion = connexions.EnumerateArray().Single();
        connexion.GetProperty("nomBanque").GetString().ShouldBe("Revolut");
        connexion.GetProperty("etat").GetString().ShouldBe("Active");
        connexion.GetProperty("premierImportFini").GetBoolean().ShouldBeTrue();
        var comptes = connexion.GetProperty("comptes").EnumerateArray().ToList();
        comptes.Select(c => c.GetProperty("nom").GetString()).ShouldBe(["•••• 0189", "Épargne", "Carte"], ignoreOrder: true);
        comptes.Select(c => c.GetProperty("type").GetString()).ShouldBe(["Courant", "Epargne", "Carte"], ignoreOrder: true);
        var idConnexion = connexion.GetProperty("id").GetGuid();
        var idCourant = comptes.Single(c => c.GetProperty("type").GetString() == "Courant").GetProperty("id").GetGuid();
        (await environnement.ValeurAsync<string>("SELECT curseur_transactions FROM banking.compte WHERE id_compte = $1", idCourant)).ShouldBe(ids[^1]);

        await Outils.AttendreAsync(() => Task.FromResult(EspionPaiements.Recus.Count(m => m.IdConnexion == idConnexion && m.IdCompte == idCourant) == 3), description: "trois paquets");
        var messages = EspionPaiements.Recus.Where(m => m.IdConnexion == idConnexion && m.IdCompte == idCourant).ToList();
        messages.Sum(m => m.Comptabilises.Count).ShouldBe(1201);
        messages.Select(m => m.Comptabilises.Count).OrderDescending().ShouldBe([500, 500, 201]);
        messages.Count(m => m.EnAttente is not null).ShouldBe(1);
        messages.Single(m => m.EnAttente is not null).EnAttente!.Select(p => p.Libelle).ShouldBe(["EN ATTENTE 1", "EN ATTENTE 2"], ignoreOrder: true);
        messages.ShouldAllBe(m => m.PremierImport && m.IdUtilisateur != Guid.Empty);
        var tous = messages.SelectMany(m => m.Comptabilises).ToList();
        tous.Select(p => p.Identifiant).Distinct().Count().ShouldBe(1201);
        tous.Single(p => p.Identifiant == ids[0]).Montant.ShouldBe(-12.3456m);
        var netflix = tous.Single(p => p.Identifiant == ids[30]);
        (netflix.CodeMcc, netflix.MontantOrigine, netflix.DeviseOrigine, netflix.IdentifiantMarchand).ShouldBe(("4899", -15.99m, "USD", "netflix"));
        var serialise = JsonSerializer.Serialize(messages);
        serialise.ShouldNotContain("Dupont");
        serialise.ShouldNotContain("FR7630006");
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.compte WHERE nom LIKE '%Dupont%' OR nom LIKE '%30006%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Une_synchronisation_suivante_repart_du_curseur()
    {
        var (_, idConnexion, distante) = await ConnexionImporteeAsync();
        var compte = distante.Comptes[0].Id;
        var nouveaux = Enumerable.Range(0, 3).Select(_ => new TransactionFausse(SaltEdge.NouvelId(), compte, new DateOnly(2026, 12, 1), -9.99m)).ToList();
        nouveaux.ForEach(distante.Transactions.Add);

        await RejouerAsync(distante, idConnexion);
        var message = EspionPaiements.Recus.Single(m => m.IdConnexion == idConnexion && !m.PremierImport && m.Comptabilises.Count > 0);
        message.Comptabilises.Select(p => p.Identifiant).ShouldBe(nouveaux.Select(t => t.Id));
        message.EnAttente!.Count.ShouldBe(1);
        var depuis = SaltEdge.RequetesVers("GET", "transactions").Last(r => r.Chemin.Contains(distante.Id, StringComparison.Ordinal) && r.Chemin.Contains("pending=false", StringComparison.Ordinal));
        depuis.Chemin.ShouldContain("from_id=");
    }

    [Fact]
    public async Task Les_callbacks_forges_rejoues_ou_inconnus_sont_refuses_ou_ignores()
    {
        var (_, _, idClient) = await _banque.UtilisateurAvecClientAsync();
        var distante = SaltEdge.TerminerConnexion(idClient, "bnp_fr", "BNP");

        var (corps, signature) = SaltEdge.Callback(AdresseCallbacks + "success", idClient, distante.Id);
        (await _banque.EnvoyerAsync("success", corps, null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _banque.EnvoyerAsync("success", corps, "pas-du-base64")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _banque.EnvoyerAsync("success", corps.Replace(distante.Id, "999999", StringComparison.Ordinal), signature)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (var autreCle = System.Security.Cryptography.RSA.Create(2048))
        {
            var forgee = Convert.ToBase64String(autreCle.SignData(Encoding.UTF8.GetBytes(AdresseCallbacks + "success|" + corps), System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1));
            (await _banque.EnvoyerAsync("success", corps, forgee)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var autreType = await _banque.CallbackAsync("success", idClient, distante.Id, signeVers: "fail"))
        {
            autreType.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var ancien = await _banque.CallbackAsync("success", idClient, distante.Id, DateTimeOffset.UtcNow.AddHours(-2)))
        {
            ancien.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        (await _banque.EnvoyerAsync("inconnu", corps, signature)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using (var clientInconnu = await _banque.CallbackAsync("success", "424242424242", distante.Id))
        {
            clientInconnu.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await environnement.AttendreMessagesTraitesAsync(distante.Id);
        SaltEdge.RequetesVers("GET", "connections/" + distante.Id).ShouldBeEmpty();
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.connexion WHERE identifiant_fournisseur = $1", distante.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task Un_callback_qui_designe_la_connexion_d_un_autre_client_n_importe_rien()
    {
        var (_, _, idVictime) = await _banque.UtilisateurAvecClientAsync();
        var (_, subPirate, idPirate) = await _banque.UtilisateurAvecClientAsync();
        var victime = SaltEdge.TerminerConnexion(idVictime, "lcl_fr", "LCL");
        victime.Comptes.Add(new CompteFaux(SaltEdge.NouvelId(), "Compte", "checking", "EUR"));

        using (var reponse = await _banque.CallbackAsync("success", idPirate, victime.Id))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(() => Task.FromResult(SaltEdge.RequetesVers("GET", "connections/" + victime.Id).Count > 0), description: "relecture chez le fournisseur");
        await environnement.AttendreMessagesTraitesAsync(victime.Id);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.connexion WHERE id_utilisateur = $1", await _banque.IdUtilisateurAsync(subPirate))).ShouldBe(0);
        SaltEdge.RequetesVers("GET", "accounts?connection_id=" + victime.Id).ShouldBeEmpty();
    }

    [Fact]
    public async Task Une_seconde_connexion_a_une_banque_deja_connectee_est_refusee_puis_revoquee()
    {
        var (client, _, distante) = await ConnexionImporteeAsync();
        using (var reponse = await client.PostAsJsonAsync("/v1/connexions", new { codeBanque = distante.CodeBanque }, _annulation))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await reponse.CodeErreurAsync()).ShouldBe("banque-deja-connectee");
        }

        var doublon = SaltEdge.TerminerConnexion(distante.IdClient, distante.CodeBanque, distante.NomBanque);
        using (var callback = await _banque.CallbackAsync("success", distante.IdClient, doublon.Id))
        {
            callback.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(() => Task.FromResult(!SaltEdge.Existe(doublon.Id)), description: "doublon révoqué");
        var connexions = await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation);
        connexions.GetArrayLength().ShouldBe(1);
        var signal = connexions[0].GetProperty("tentativeDoublonLe").GetDateTimeOffset();
        (DateTimeOffset.UtcNow - signal).ShouldBeLessThan(TimeSpan.FromMinutes(1));

        // Le signal s'efface au bout d'une heure : l'écran ne propose plus le renouvellement.
        await environnement.ExecuterAsync(
            "UPDATE banking.connexion SET tentative_doublon_le = now() - interval '61 minutes' WHERE identifiant_fournisseur = $1",
            distante.Id);
        (await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation))[0].GetProperty("tentativeDoublonLe").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Deux_connexions_simultanees_a_la_meme_banque_n_en_creent_qu_une_et_revoquent_l_autre()
    {
        var (client, _, idClient) = await _banque.UtilisateurAvecClientAsync();
        var premiere = SaltEdge.TerminerConnexion(idClient, "boursorama_fr", "Boursorama");
        var seconde = SaltEdge.TerminerConnexion(idClient, "boursorama_fr", "Boursorama");
        await Task.WhenAll(CallbackAsync(premiere), CallbackAsync(seconde));

        await Outils.AttendreAsync(() => Task.FromResult(SaltEdge.Existe(premiere.Id) != SaltEdge.Existe(seconde.Id)), description: "une connexion révoquée");
        var gardee = SaltEdge.Existe(premiere.Id) ? premiere : seconde;
        await _banque.AttendreSynchroAsync(gardee.Id);
        var connexions = await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation);
        connexions.GetArrayLength().ShouldBe(1);
        connexions[0].GetProperty("tentativeDoublonLe").ValueKind.ShouldBe(JsonValueKind.String);
        (await environnement.ValeurAsync<string>(
            "SELECT c.identifiant_fournisseur FROM banking.connexion c JOIN banking.client_bancaire k USING (id_utilisateur) WHERE k.identifiant_fournisseur = $1",
            idClient)).ShouldBe(gardee.Id);
    }

    [Fact]
    public async Task Deux_connexions_simultanees_au_dela_de_la_limite_n_en_creent_qu_une_et_revoquent_l_autre()
    {
        var (client, sub, idClient) = await _banque.UtilisateurAvecClientAsync();
        var idUtilisateur = await _banque.IdUtilisateurAsync(sub);
        await InsererConnexionsAsync(idUtilisateur, 4);
        var premiere = SaltEdge.TerminerConnexion(idClient, "lcl_fr", "LCL");
        var seconde = SaltEdge.TerminerConnexion(idClient, "cic_fr", "CIC");
        await Task.WhenAll(CallbackAsync(premiere), CallbackAsync(seconde));

        await Outils.AttendreAsync(() => Task.FromResult(SaltEdge.Existe(premiere.Id) != SaltEdge.Existe(seconde.Id)), description: "une connexion révoquée");
        await _banque.AttendreSynchroAsync(SaltEdge.Existe(premiere.Id) ? premiere.Id : seconde.Id);
        (await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation)).GetArrayLength().ShouldBe(5);

        // Une sixième, au retour de l'écran du fournisseur, est révoquée sans rien créer.
        var sixieme = SaltEdge.TerminerConnexion(idClient, "hsbc_fr", "HSBC");
        await CallbackAsync(sixieme);
        await Outils.AttendreAsync(() => Task.FromResult(!SaltEdge.Existe(sixieme.Id)), description: "sixième révoquée");
        (await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation)).GetArrayLength().ShouldBe(5);
    }

    [Fact]
    public async Task Une_synchronisation_ne_tient_aucune_transaction_pendant_un_appel_au_fournisseur_et_rejoue_un_signal_recu_entre_temps()
    {
        var (client, idConnexion, distante) = await ConnexionImporteeAsync();
        var lectures = SaltEdge.RequetesVers("GET", "connections/" + distante.Id).Count;
        var pause = SaltEdge.Suspendre(distante.Id);
        try
        {
            await CallbackAsync(distante);
            await pause.Atteinte.Task.WaitAsync(TimeSpan.FromSeconds(30), _annulation);
            await CallbackAsync(distante);
            await Outils.AttendreAsync(
                async () => await environnement.ValeurAsync<bool>("SELECT synchro_redemandee FROM banking.connexion WHERE id_connexion = $1", idConnexion),
                description: "synchronisation redemandée");

            // Pendant l'appel suspendu : aucune transaction ouverte, la connexion se lit, se modifie et se supprime
            // sans attendre.
            await Task.Delay(TimeSpan.FromSeconds(2), _annulation);
            (await environnement.ValeurAsync<string>(
                """
                SELECT coalesce(string_agg(query, ' | '), '') FROM pg_catalog.pg_stat_activity
                WHERE datname = pg_catalog.current_database() AND pid <> pg_catalog.pg_backend_pid()
                  AND state LIKE 'idle in transaction%' AND now() - state_change > interval '1 second'
                """)).ShouldBeEmpty();
            (await environnement.ValeurAsync<long>(
                "SELECT count(*) FROM banking.connexion WHERE id_connexion = $1 AND synchro_bail_jusqu_au > now() + interval '5 minutes'",
                idConnexion)).ShouldBe(1);
            using var renouvellement = await client.PostAsync($"/v1/connexions/{idConnexion}/renouvellement", null, _annulation);
            renouvellement.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        finally
        {
            pause.Reprise.TrySetResult();
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<bool>("SELECT synchro_bail_jusqu_au IS NULL AND NOT synchro_redemandee FROM banking.connexion WHERE id_connexion = $1", idConnexion),
            description: "bail rendu");
        SaltEdge.RequetesVers("GET", "connections/" + distante.Id).Count.ShouldBe(lectures + 2);
    }

    [Fact]
    public async Task La_relance_differee_ne_relit_la_connexion_que_si_le_signal_n_a_pas_ete_traite()
    {
        var (_, idConnexion, distante) = await ConnexionImporteeAsync();
        var idUtilisateur = await environnement.ValeurAsync<Guid>("SELECT id_utilisateur FROM banking.connexion WHERE id_connexion = $1", idConnexion);
        var chemin = "connections/" + distante.Id;

        // Signal déjà traité : la relance ne relit rien.
        var lectures = SaltEdge.RequetesVers("GET", chemin).Count;
        await environnement.Api.InvoquerAsync(new RelanceSynchroDemandee(idUtilisateur, idConnexion), _annulation);
        SaltEdge.RequetesVers("GET", chemin).Count.ShouldBe(lectures);

        // Bail encore tenu et signal en attente : la relance est reprogrammée, sans lecture.
        await environnement.ExecuterAsync(
            "UPDATE banking.connexion SET synchro_bail_jusqu_au = now() + interval '5 minutes', synchro_redemandee = true WHERE id_connexion = $1",
            idConnexion);
        var programmees = await RelancesProgrammeesAsync();
        await environnement.Api.InvoquerAsync(new RelanceSynchroDemandee(idUtilisateur, idConnexion), _annulation);
        SaltEdge.RequetesVers("GET", chemin).Count.ShouldBe(lectures);
        (await RelancesProgrammeesAsync()).ShouldBe(programmees + 1);

        // Détenteur arrêté sans traiter le signal (bail expiré) : la relance relit la connexion.
        var nouveau = new TransactionFausse(SaltEdge.NouvelId(), distante.Comptes[0].Id, new DateOnly(2026, 12, 1), -7m);
        distante.Transactions.Add(nouveau);
        await environnement.ExecuterAsync("UPDATE banking.connexion SET synchro_bail_jusqu_au = now() - interval '1 second' WHERE id_connexion = $1", idConnexion);
        await environnement.Api.InvoquerAsync(new RelanceSynchroDemandee(idUtilisateur, idConnexion), _annulation);
        SaltEdge.RequetesVers("GET", chemin).Count.ShouldBe(lectures + 1);
        EspionPaiements.Recus.ShouldContain(m => m.IdConnexion == idConnexion && m.Comptabilises.Any(p => p.Identifiant == nouveau.Id));
        (await environnement.ValeurAsync<bool>(
            "SELECT synchro_bail_jusqu_au IS NULL AND NOT synchro_redemandee FROM banking.connexion WHERE id_connexion = $1", idConnexion)).ShouldBeTrue();
    }

    [Fact]
    public async Task Une_page_du_fournisseur_lente_de_onze_secondes_n_est_ni_coupee_ni_redemandee()
    {
        var (_, idConnexion, distante) = await ConnexionImporteeAsync();
        var avant = SaltEdge.Requetes.Count;
        var pause = SaltEdge.Suspendre(distante.Id);
        try
        {
            await CallbackAsync(distante);
            await pause.Atteinte.Task.WaitAsync(TimeSpan.FromSeconds(30), _annulation);
            await Task.Delay(TimeSpan.FromSeconds(11), _annulation);
        }
        finally
        {
            pause.Reprise.TrySetResult();
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<bool>("SELECT synchro_bail_jusqu_au IS NULL FROM banking.connexion WHERE id_connexion = $1", idConnexion),
            description: "synchronisation terminée");
        var lectures = SaltEdge.Requetes.Skip(avant)
            .Where(r => r.Methode == "GET" && r.Chemin.StartsWith("transactions?connection_id=" + distante.Id + "&", StringComparison.Ordinal))
            .ToList();
        lectures.ShouldNotBeEmpty();
        lectures.GroupBy(r => r.Chemin, StringComparer.Ordinal).ShouldAllBe(g => g.Count() == 1);
        (await environnement.ValeurAsync<bool>("SELECT echecs_depuis IS NULL FROM banking.connexion WHERE id_connexion = $1", idConnexion)).ShouldBeTrue();
    }

    [Fact]
    public async Task Une_synchronisation_suspendue_n_empeche_pas_la_suppression_de_la_connexion()
    {
        var (client, idConnexion, distante) = await ConnexionImporteeAsync();
        var pause = SaltEdge.Suspendre(distante.Id);
        try
        {
            await CallbackAsync(distante);
            await pause.Atteinte.Task.WaitAsync(TimeSpan.FromSeconds(30), _annulation);
            using var suppression = await client.DeleteAsync($"/v1/connexions/{idConnexion}", _annulation).WaitAsync(TimeSpan.FromSeconds(10), _annulation);
            suppression.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
        finally
        {
            pause.Reprise.TrySetResult();
        }

        // La synchronisation reprise perd son bail et s'arrête sans rien recréer.
        await environnement.AttendreMessagesTraitesAsync(idConnexion.ToString());
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.connexion WHERE id_connexion = $1", idConnexion)).ShouldBe(0);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.compte WHERE id_connexion = $1", idConnexion)).ShouldBe(0);
    }

    [Fact]
    public async Task Un_paiement_en_attente_comptabilise_sous_le_meme_identifiant_apres_le_curseur_est_importe()
    {
        var (_, idConnexion, distante) = await ConnexionImporteeAsync();
        var compte = distante.Comptes[0].Id;
        var attente = distante.Transactions.Single(t => t.EnAttente);
        var suivant = new TransactionFausse(SaltEdge.NouvelId(), compte, new DateOnly(2026, 11, 5), -50m);
        distante.Transactions.Add(suivant);
        await RejouerAsync(distante, idConnexion);
        var idCompte = await environnement.ValeurAsync<Guid>("SELECT id_compte FROM banking.compte WHERE id_connexion = $1", idConnexion);
        (await environnement.ValeurAsync<string>("SELECT curseur_transactions FROM banking.compte WHERE id_compte = $1", idCompte)).ShouldBe(suivant.Id);
        (await environnement.ValeurAsync<string>("SELECT attente_plus_ancienne FROM banking.compte WHERE id_compte = $1", idCompte)).ShouldBe(attente.Id);

        distante.Transactions.Retirer(attente.Id);
        distante.Transactions.Add(attente with { EnAttente = false });
        await _banque.SynchroniserAsync(distante);
        await Outils.AttendreAsync(
            () => Task.FromResult(EspionPaiements.Recus.Any(m => m.IdCompte == idCompte && m.Comptabilises.Any(p => p.Identifiant == attente.Id))),
            description: "attente comptabilisée importée");
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<string>("SELECT statut FROM ledger.paiement WHERE id_compte = $1 AND identifiant_fournisseur = $2", idCompte, attente.Id) == "comptabilise",
            description: "paiement comptabilisé au Ledger");
        (await environnement.ValeurAsync<string?>("SELECT attente_plus_ancienne FROM banking.compte WHERE id_compte = $1", idCompte)).ShouldBeNull();
    }

    [Fact]
    public async Task La_limite_de_cinq_connexions_est_appliquee()
    {
        var (client, sub, _) = await _banque.UtilisateurAvecClientAsync();
        var idUtilisateur = await _banque.IdUtilisateurAsync(sub);
        await InsererConnexionsAsync(idUtilisateur, 5);

        using var reponse = await client.PostAsJsonAsync("/v1/connexions", new { codeBanque = "autre_fr" }, _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await reponse.CodeErreurAsync()).ShouldBe("limite-connexions");
    }

    [Fact]
    public async Task L_actualisation_a_la_demande_respecte_la_date_permise_par_la_banque()
    {
        var (client, idConnexion, distante) = await ConnexionImporteeAsync();
        using (var premiere = await client.PostAsync($"/v1/connexions/{idConnexion}/actualisation", null, _annulation))
        {
            premiere.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        distante.Actualisations.ShouldBe(1);
        using var seconde = await client.PostAsync($"/v1/connexions/{idConnexion}/actualisation", null, _annulation);
        seconde.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await seconde.CodeErreurAsync()).ShouldBe("actualisation-trop-tot");
        distante.Actualisations.ShouldBe(1);
        SaltEdge.RequetesVers("POST", $"connections/{distante.Id}/background_refresh").Count.ShouldBe(1);
    }

    [Fact]
    public async Task Un_consentement_revoque_expire_la_connexion_et_le_renouvellement_reprend_depuis_la_derniere_synchro()
    {
        var (client, idConnexion, distante) = await ConnexionImporteeAsync();
        using (var inutile = await client.PostAsync($"/v1/connexions/{idConnexion}/renouvellement", null, _annulation))
        {
            inutile.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await inutile.CodeErreurAsync()).ShouldBe("renouvellement-inutile");
        }

        SaltEdge.Consentement(distante).Statut = "revoked";
        using (var callback = await _banque.CallbackAsync("success", distante.IdClient, distante.Id))
        {
            callback.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<string>("SELECT etat FROM banking.connexion WHERE id_connexion = $1", idConnexion) == "consentement_expire",
            description: "consentement expiré");
        var derniereSynchro = await environnement.ValeurAsync<DateTime>("SELECT derniere_synchro_le FROM banking.connexion WHERE id_connexion = $1", idConnexion);
        using var renouvellement = await client.PostAsync($"/v1/connexions/{idConnexion}/renouvellement", null, _annulation);
        renouvellement.StatusCode.ShouldBe(HttpStatusCode.OK);
        var corps = JsonNode.Parse(SaltEdge.RequetesVers("POST", $"connections/{distante.Id}/reconnect").Single().Corps!)!["data"]!;
        var attendu = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(derniereSynchro, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris"))).AddDays(-1);
        corps["attempt"]!["fetch_from_date"]!.GetValue<string>().ShouldBe(attendu.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Un_echec_chez_la_banque_est_note_et_ne_passe_en_erreur_qu_apres_trois_jours()
    {
        var (client, idConnexion, distante) = await ConnexionImporteeAsync();
        distante.EchoueeLe = DateTimeOffset.UtcNow;
        using (var callback = await _banque.CallbackAsync("fail", distante.IdClient, distante.Id))
        {
            callback.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<DateTime?>("SELECT echecs_depuis FROM banking.connexion WHERE id_connexion = $1", idConnexion) is not null,
            description: "échec noté");
        (await environnement.ValeurAsync<string>("SELECT etat FROM banking.connexion WHERE id_connexion = $1", idConnexion)).ShouldBe("active");

        await environnement.ExecuterAsync("UPDATE banking.connexion SET echecs_depuis = now() - interval '3 days 1 minute' WHERE id_connexion = $1", idConnexion);
        using (var callback = await _banque.CallbackAsync("fail", distante.IdClient, distante.Id))
        {
            callback.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<string>("SELECT etat FROM banking.connexion WHERE id_connexion = $1", idConnexion) == "en_erreur",
            description: "passage en erreur");

        distante.EchoueeLe = null;
        distante.ReussieLe = DateTimeOffset.UtcNow;
        using (var reprise = await _banque.CallbackAsync("success", distante.IdClient, distante.Id))
        {
            reprise.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<string>("SELECT etat FROM banking.connexion WHERE id_connexion = $1", idConnexion) == "active",
            description: "retour à l'état actif");
        (await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation)).EnumerateArray().Single().GetProperty("etat").GetString().ShouldBe("Active");
    }

    [Fact]
    public async Task Un_signal_recu_pendant_une_synchronisation_est_traite_sur_l_etat_relu_en_base()
    {
        var (_, idConnexion, distante) = await ConnexionImporteeAsync();
        distante.EchoueeLe = DateTimeOffset.UtcNow;
        using (var premier = await _banque.CallbackAsync("fail", distante.IdClient, distante.Id))
        {
            premier.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await environnement.AttendreMessagesTraitesAsync(distante.Id);
        (await environnement.ValeurAsync<DateTime?>("SELECT echecs_depuis FROM banking.connexion WHERE id_connexion = $1", idConnexion)).ShouldNotBeNull();

        // La synchronisation suivante s'arrête à sa première lecture chez le fournisseur, la connexion déjà chargée.
        var pause = SaltEdge.SuspendreLecture(distante.Id);
        using (var second = await _banque.CallbackAsync("fail", distante.IdClient, distante.Id))
        {
            second.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await pause.Atteinte.Task.WaitAsync(TimeSpan.FromSeconds(30), _annulation);

        // Pendant ce temps, les échecs durent depuis trois jours et un troisième signal arrive : il est mis en attente.
        await environnement.ExecuterAsync("UPDATE banking.connexion SET echecs_depuis = now() - interval '3 days 1 minute' WHERE id_connexion = $1", idConnexion);
        using (var troisieme = await _banque.CallbackAsync("fail", distante.IdClient, distante.Id))
        {
            troisieme.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<bool>("SELECT synchro_redemandee FROM banking.connexion WHERE id_connexion = $1", idConnexion),
            description: "synchronisation redemandée");

        // Le passage en cours décide sur la connexion chargée avant ; le passage redemandé, sur celle relue en base.
        pause.Reprise.SetResult();
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<string>("SELECT etat FROM banking.connexion WHERE id_connexion = $1", idConnexion) == "en_erreur",
            description: "passage en erreur");
    }

    [Fact]
    public async Task Une_panne_du_fournisseur_compte_comme_un_echec_puis_le_message_est_repris()
    {
        var (_, idConnexion, distante) = await ConnexionImporteeAsync();
        var avant = await environnement.ValeurAsync<DateTime>("SELECT derniere_synchro_le FROM banking.connexion WHERE id_connexion = $1", idConnexion);
        distante.PanneLecture = true;
        using (var callback = await _banque.CallbackAsync("success", distante.IdClient, distante.Id))
        {
            callback.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<DateTime?>("SELECT echecs_depuis FROM banking.connexion WHERE id_connexion = $1", idConnexion) is not null,
            description: "panne notée");
        distante.PanneLecture = false;
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<DateTime>("SELECT derniere_synchro_le FROM banking.connexion WHERE id_connexion = $1", idConnexion) > avant,
            TimeSpan.FromSeconds(45),
            "reprise après la panne");
        (await environnement.ValeurAsync<DateTime?>("SELECT echecs_depuis FROM banking.connexion WHERE id_connexion = $1", idConnexion)).ShouldBeNull();
    }

    [Fact]
    public async Task Un_autre_utilisateur_ne_voit_ni_ne_touche_les_connexions_d_autrui()
    {
        var (proprietaire, idConnexion, distante) = await ConnexionImporteeAsync();
        using var autre = await environnement.UtilisateurPretAsync();
        (await autre.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation)).GetArrayLength().ShouldBe(0);
        (await autre.GetFromJsonAsync<JsonElement>("/v1/comptes", _annulation)).GetArrayLength().ShouldBe(0);
        (await autre.DeleteAsync($"/v1/connexions/{idConnexion}", _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await autre.PostAsync($"/v1/connexions/{idConnexion}/actualisation", null, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await autre.PostAsync($"/v1/connexions/{idConnexion}/renouvellement", null, _annulation)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        SaltEdge.Existe(distante.Id).ShouldBeTrue();
        distante.Actualisations.ShouldBe(0);
        (await proprietaire.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation)).GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Supprimer_une_connexion_la_supprime_chez_le_fournisseur_avec_ses_comptes()
    {
        var (client, idConnexion, distante) = await ConnexionImporteeAsync();
        using var reponse = await client.DeleteAsync($"/v1/connexions/{idConnexion}", _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        SaltEdge.Existe(distante.Id).ShouldBeFalse();
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.compte WHERE id_connexion = $1", idConnexion)).ShouldBe(0);
        (await client.GetFromJsonAsync<JsonElement>("/v1/connexions", _annulation)).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Supprimer_son_compte_supprime_le_client_chez_le_fournisseur_et_les_donnees_bancaires()
    {
        var sub = Guid.NewGuid().ToString();
        var (_, idConnexion, distante) = await ConnexionImporteeAsync(sub);
        using var recent = environnement.Api.ClientPour(environnement.Jetons.Creer(sub, authentifieLe: DateTimeOffset.UtcNow.AddSeconds(-30)));
        using var reponse = await recent.DeleteAsync("/v1/me", _annulation);
        reponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM users.utilisateur WHERE sub_keycloak = $1", sub) == 0,
            description: "compte supprimé");
        SaltEdge.ClientExiste(distante.IdClient).ShouldBeFalse();
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.connexion WHERE id_connexion = $1", idConnexion)).ShouldBe(0);
        (await environnement.ValeurAsync<long>("SELECT count(*) FROM banking.client_bancaire WHERE identifiant_fournisseur = $1", distante.IdClient)).ShouldBe(0);
    }

    // Connexion importée : un compte courant, deux paiements comptabilisés, un en attente.
    private async Task<(HttpClient Client, Guid IdConnexion, ConnexionFausse Distante)> ConnexionImporteeAsync(string? sub = null)
    {
        var (client, _, idClient) = await _banque.UtilisateurAvecClientAsync(sub);
        var distante = SaltEdge.TerminerConnexion(idClient, "revolut_fr", "Revolut");
        var compte = SaltEdge.NouvelId();
        distante.Comptes.Add(new CompteFaux(compte, "Compte courant", "checking", "EUR"));
        distante.Transactions.Add(new TransactionFausse(SaltEdge.NouvelId(), compte, new DateOnly(2026, 11, 2), -20m));
        distante.Transactions.Add(new TransactionFausse(SaltEdge.NouvelId(), compte, new DateOnly(2026, 11, 3), -30m));
        distante.Transactions.Add(new TransactionFausse(SaltEdge.NouvelId(), compte, new DateOnly(2026, 11, 4), -40m, EnAttente: true));
        using (var reponse = await _banque.CallbackAsync("success", idClient, distante.Id))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await _banque.AttendreSynchroAsync(distante.Id);
        var idConnexion = await environnement.ValeurAsync<Guid>("SELECT id_connexion FROM banking.connexion WHERE identifiant_fournisseur = $1", distante.Id);
        return (client, idConnexion, distante);
    }

    // Relances différées en attente dans la boîte de réception durable.
    private Task<long> RelancesProgrammeesAsync() =>
        environnement.ValeurAsync<long>(
            "SELECT count(*) FROM wolverine.wolverine_incoming_envelopes WHERE status = 'Scheduled' AND message_type LIKE '%RelanceSynchroDemandee%'");

    // Connexions déjà en base, sans compte, à des banques fictives.
    private async Task InsererConnexionsAsync(Guid idUtilisateur, int nombre)
    {
        for (var i = 0; i < nombre; i++)
        {
            await environnement.ExecuterAsync(
                "INSERT INTO banking.connexion (id_connexion, id_utilisateur, identifiant_fournisseur, code_banque, nom_banque, etat, fin_consentement, cree_le) VALUES ($1, $2, $3, $4, 'Banque', 'active', now() + interval '90 days', now())",
                Guid.CreateVersion7(),
                idUtilisateur,
                SaltEdge.NouvelId(),
                "banque_" + i.ToString(CultureInfo.InvariantCulture));
        }
    }

    // Callback de succès signé pour une connexion du faux fournisseur.
    private async Task CallbackAsync(ConnexionFausse distante)
    {
        using var reponse = await _banque.CallbackAsync("success", distante.IdClient, distante.Id);
        reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // Rejoue un callback de succès et attend la synchronisation suivante.
    private async Task RejouerAsync(ConnexionFausse distante, Guid idConnexion)
    {
        var avant = await environnement.ValeurAsync<DateTime>("SELECT derniere_synchro_le FROM banking.connexion WHERE id_connexion = $1", idConnexion);
        using (var reponse = await _banque.CallbackAsync("success", distante.IdClient, distante.Id))
        {
            reponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<DateTime>("SELECT derniere_synchro_le FROM banking.connexion WHERE id_connexion = $1", idConnexion) > avant,
            description: "nouvelle synchronisation");
        await Outils.AttendreAsync(() => Task.FromResult(EspionPaiements.Recus.Any(m => m.IdConnexion == idConnexion && !m.PremierImport)), description: "paiements publiés");
    }

    // Connexion Revolut terminée chez le fournisseur : quatre comptes (dont un d'un type inconnu) ; 1 203 paiements
    // du compte courant, parmi lesquels un doublon, une devise illisible et un paiement Netflix complet ; deux
    // paiements en attente et un crédit sur l'épargne.
    private (ConnexionFausse Distante, List<string> Ids) ConnexionRevolut(string idClient)
    {
        var distante = SaltEdge.TerminerConnexion(idClient, "revolut_fr", "Revolut");
        distante.Comptes.Add(new CompteFaux(SaltEdge.NouvelId(), "FR76 3000 6000 0112 3456 7890 189", "checking", "EUR"));
        distante.Comptes.Add(new CompteFaux(SaltEdge.NouvelId(), "Épargne", "savings", "EUR"));
        distante.Comptes.Add(new CompteFaux(SaltEdge.NouvelId(), "Carte", "credit_card", "USD"));
        distante.Comptes.Add(new CompteFaux(SaltEdge.NouvelId(), "Inconnu", "crypto", "XBTX"));
        var courant = distante.Comptes[0].Id;
        var debut = new DateOnly(2025, 1, 1);
        var ids = new List<string>();
        for (var i = 0; i < 1203; i++)
        {
            var id = SaltEdge.NouvelId();
            ids.Add(id);
            var transaction = i switch
            {
                10 => new TransactionFausse(id, courant, debut, -1m, Doublon: true),
                20 => new TransactionFausse(id, courant, debut, -1m, Devise: "EURO"),
                30 => new TransactionFausse(id, courant, debut, -14.99m, Libelle: "NETFLIX.COM", Mcc: "4899", MontantOrigine: -15.99m, DeviseOrigine: "USD", Marchand: "netflix"),
                _ => new TransactionFausse(id, courant, debut.AddDays(i % 600), -12.3456m - i),
            };
            distante.Transactions.Add(transaction);
        }

        distante.Transactions.Add(new TransactionFausse(SaltEdge.NouvelId(), courant, debut, -5m, EnAttente: true, Libelle: "EN ATTENTE 1"));
        distante.Transactions.Add(new TransactionFausse(SaltEdge.NouvelId(), courant, debut, -6m, EnAttente: true, Libelle: "EN ATTENTE 2"));
        distante.Transactions.Add(new TransactionFausse(SaltEdge.NouvelId(), distante.Comptes[1].Id, debut, 100m));

        return (distante, ids);
    }
}
