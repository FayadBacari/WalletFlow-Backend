using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;
using WalletFlow.IntegrationTests.Ledger;
using WalletFlow.Subscriptions.Contracts;

namespace WalletFlow.IntegrationTests.Securite;

// Identifiants de toutes les données d'un utilisateur rempli dans chaque module.
public sealed record DonneesRemplies(
    Import Import,
    Guid IdUtilisateur,
    Guid IdConnexion,
    Guid IdCompte,
    Guid IdPaiement,
    Guid IdCategorie,
    Guid IdRegle,
    Guid IdAbonnement,
    Guid IdAlerte);

// Remplit chaque module pour un utilisateur : connexion, comptes, paiements, catégorie, règle, abonnement, alerte.
public sealed class DonneesUtilisateur(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly LedgerOutils _ledger = new(environnement);

    // Utilisateur rempli ; renvoie les identifiants de ses données.
    public async Task<DonneesRemplies> RemplirAsync(string? sub = null)
    {
        var jour = BanqueSimulee.AujourdhuiParis();
        var import = await _ledger.ImporterAsync(
            c => new[] { -95, -65, -35 }.Select(j => new TransactionFausse(_ledger.Banque.SaltEdge.NouvelId(), c, jour.AddDays(j), -13.49m, Libelle: "PRLV SEPA NETFLIX"))
                .Append(new TransactionFausse(_ledger.Banque.SaltEdge.NouvelId(), c, jour.AddDays(-3), -42m, Libelle: "CB BOULANGERIE PAUL")),
            sub);
        var idUtilisateur = await _ledger.Banque.IdUtilisateurAsync(import.Sub);
        var idConnexion = await environnement.ValeurAsync<Guid>("SELECT id_connexion FROM banking.connexion WHERE identifiant_fournisseur = $1", import.Distante.Id);
        var idCategorie = await _ledger.CreerCategorieAsync(import.Client, "Sorties " + Guid.NewGuid().ToString("N")[..6]);
        var idPaiement = await environnement.ValeurAsync<Guid>(
            "SELECT id_paiement FROM ledger.paiement WHERE id_compte = $1 AND libelle = 'CB BOULANGERIE PAUL'", import.IdCompte);
        (await _ledger.ChoisirAsync(import.Client, idPaiement, idCategorie, similaires: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var idRegle = await environnement.ValeurAsync<Guid>("SELECT id_regle FROM ledger.regle_classement WHERE id_utilisateur = $1", idUtilisateur);

        await Outils.AttendreAsync(
            async () => (await import.Client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation)).GetArrayLength() == 1,
            description: "abonnement détecté");
        var idAbonnement = (await import.Client.GetFromJsonAsync<JsonElement>("/v1/abonnements", _annulation))[0].GetProperty("id").GetGuid();
        await environnement.Api.PublierAsync(new HausseDePrixDetectee(idUtilisateur, idAbonnement, "Netflix", 13.49m, Guid.NewGuid(), jour, 15.99m, "EUR"));
        await Outils.AttendreAsync(
            async () => (await import.Client.GetFromJsonAsync<JsonElement>("/v1/alertes", _annulation)).GetProperty("alertes").GetArrayLength() == 1,
            description: "alerte créée");
        var idAlerte = (await import.Client.GetFromJsonAsync<JsonElement>("/v1/alertes", _annulation)).GetProperty("alertes")[0].GetProperty("id").GetGuid();

        // Choix gardé d'une attente disparue, écrit directement : la chaîne qui le produit est couverte par PaiementsTests.
        await environnement.ExecuterAsync(
            """
            INSERT INTO ledger.choix_attente (id_choix, id_compte, id_utilisateur, id_categorie, date_operation, montant, devise, cle_marchand, importe_le, cree_le)
            VALUES ($1, $2, $3, $4, $5, -9.9, 'EUR', NULL, now(), now())
            """,
            Guid.CreateVersion7(),
            import.IdCompte,
            idUtilisateur,
            idCategorie,
            jour);
        return new DonneesRemplies(import, idUtilisateur, idConnexion, import.IdCompte, idPaiement, idCategorie, idRegle, idAbonnement, idAlerte);
    }

    // Nombre de lignes de l'utilisateur dans chaque table des modules qui a une colonne id_utilisateur.
    public async Task<IReadOnlyDictionary<string, long>> LignesParTableAsync(Guid idUtilisateur)
    {
        var tables = new List<string>();
        await using (var source = Npgsql.NpgsqlDataSource.Create(environnement.ChaineSuper))
        await using (var commande = source.CreateCommand(
            """
            SELECT table_schema || '.' || table_name FROM information_schema.columns
            WHERE column_name = 'id_utilisateur' AND table_schema IN ('users', 'banking', 'ledger', 'subscriptions', 'notifications')
            ORDER BY 1
            """))
        await using (var lecteur = await commande.ExecuteReaderAsync(_annulation))
        {
            while (await lecteur.ReadAsync(_annulation))
            {
                tables.Add(lecteur.GetString(0));
            }
        }

        var lignes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            lignes[table] = await environnement.ValeurAsync<long>($"SELECT count(*) FROM {table} WHERE id_utilisateur = $1", idUtilisateur);
        }

        return lignes;
    }
}
