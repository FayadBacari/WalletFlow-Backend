using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Ledger;

// Import de paiements par la vraie chaîne (faux Salt Edge → Banking → Ledger) et lectures de l'API du Ledger.
public sealed class LedgerOutils(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;

    public BanqueSimulee Banque { get; } = new(environnement);

    // Utilisateur avec une connexion d'un compte courant en euros ; attend que le Ledger ait les paiements.
    public async Task<Import> ImporterAsync(Func<string, IEnumerable<TransactionFausse>> paiements, string? sub = null, string devise = "EUR")
    {
        var (client, vraiSub, idClient) = await Banque.UtilisateurAvecClientAsync(sub);
        var compte = Banque.SaltEdge.NouvelId();
        var liste = paiements(compte).ToList();
        var distante = await Banque.ConnecterAsync(idClient, d =>
        {
            d.Comptes.Add(new CompteFaux(compte, "Compte courant", "checking", devise));
            liste.ForEach(d.Transactions.Add);
        });
        var import = new Import(client, vraiSub, distante, compte, await Banque.IdCompteAsync(compte));
        await AttendrePaiementsAsync(import, liste.Count);
        return import;
    }

    // Ajoute des paiements chez la banque, retire des attentes, synchronise et attend le nombre de paiements attendu.
    public async Task SynchroniserAsync(Import import, int attendus, IEnumerable<TransactionFausse>? ajouts = null, IEnumerable<string>? retraits = null)
    {
        foreach (var id in retraits ?? [])
        {
            import.Distante.Transactions.Retirer(id);
        }

        foreach (var transaction in ajouts ?? [])
        {
            import.Distante.Transactions.Add(transaction);
        }

        await Banque.SynchroniserAsync(import.Distante);
        await AttendrePaiementsAsync(import, attendus);
    }

    // Attend que le Ledger ait exactement ce nombre de paiements pour le compte.
    public Task AttendrePaiementsAsync(Import import, int attendus) =>
        Outils.AttendreAsync(
            async () => await environnement.ValeurAsync<long>("SELECT count(*) FROM ledger.paiement WHERE id_compte = $1", import.IdCompte) == attendus,
            description: $"{attendus} paiements dans le Ledger");

    // Identifiant interne d'un paiement du fournisseur.
    public async Task<Guid> IdPaiementAsync(Import import, string identifiant) =>
        await environnement.ValeurAsync<Guid>(
            "SELECT id_paiement FROM ledger.paiement WHERE id_compte = $1 AND identifiant_fournisseur = $2", import.IdCompte, identifiant);

    // Catégories visibles, par code système ou par nom pour celles de l'utilisateur.
    public async Task<IReadOnlyDictionary<string, Guid>> CategoriesAsync(HttpClient client)
    {
        var categories = await client.GetFromJsonAsync<JsonElement>("/v1/categories", _annulation);
        return categories.EnumerateArray().ToDictionary(
            c => c.GetProperty("codeSysteme").GetString() ?? c.GetProperty("nom").GetString()!,
            c => c.GetProperty("id").GetGuid(),
            StringComparer.Ordinal);
    }

    // Crée une catégorie et renvoie son identifiant.
    public async Task<Guid> CreerCategorieAsync(HttpClient client, string nom, Guid? idParent = null, string couleur = "#1E88E5")
    {
        using var reponse = await client.PostAsJsonAsync("/v1/categories", new { nom, couleur, idParent }, _annulation);
        reponse.StatusCode.ShouldBe(System.Net.HttpStatusCode.Created);
        return (await reponse.Content.ReadFromJsonAsync<JsonElement>(_annulation)).GetProperty("id").GetGuid();
    }

    // Un paiement lu par l'API.
    public async Task<JsonElement> PaiementAsync(HttpClient client, Guid id) =>
        await client.GetFromJsonAsync<JsonElement>($"/v1/paiements/{id}", _annulation);

    // Tous les paiements, page après page.
    public async Task<IReadOnlyList<JsonElement>> TousAsync(HttpClient client, int taille = 100, string filtres = "")
    {
        var tous = new List<JsonElement>();
        string? apres = null;
        do
        {
            var adresse = $"/v1/paiements?taille={taille}{filtres}" + (apres is null ? string.Empty : "&apres=" + Uri.EscapeDataString(apres));
            var page = await client.GetFromJsonAsync<JsonElement>(adresse, _annulation);
            tous.AddRange(page.GetProperty("elements").EnumerateArray());
            apres = page.GetProperty("suivant").GetString();
        }
        while (apres is not null);
        return tous;
    }

    // Change la catégorie d'un paiement.
    public async Task<HttpResponseMessage> ChoisirAsync(HttpClient client, Guid idPaiement, Guid idCategorie, bool similaires = false) =>
        await client.PutAsJsonAsync($"/v1/paiements/{idPaiement}/categorie", new { idCategorie, appliquerAuxSimilaires = similaires }, _annulation);
}

// Utilisateur et connexion importée.
public sealed record Import(HttpClient Client, string Sub, ConnexionFausse Distante, string Compte, Guid IdCompte);
