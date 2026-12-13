using Npgsql;
using Shouldly;
using WalletFlow.IntegrationTests.Infrastructure;

namespace WalletFlow.IntegrationTests.Ledger;

// File des paiements partagée en 5 voies par utilisateur : un utilisateur dont l'enregistrement est bloqué ne fait
// pas attendre les utilisateurs des autres voies, et ses paquets passent dès qu'il est débloqué. Sur six autres
// utilisateurs, au moins un tombe dans une autre voie que le bloqué (sauf une fois sur 15 625) ; avec une seule
// file séquentielle, aucun ne passerait.
public sealed class FilePaiementsTests(EnvironnementTests environnement)
{
    private readonly CancellationToken _annulation = TestContext.Current.CancellationToken;
    private readonly LedgerOutils _ledger = new(environnement);

    [Fact]
    public async Task Un_utilisateur_bloque_ne_fait_pas_attendre_les_utilisateurs_des_autres_voies()
    {
        var bloque = await UtilisateurAsync();
        var autres = new List<(Guid Id, string IdClient)>();
        for (var i = 0; i < 6; i++)
        {
            autres.Add(await UtilisateurAsync());
        }

        // Le verrou exclusif du classement du bloqué arrête l'enregistrement de ses paiements.
        await using var connexion = new NpgsqlConnection(environnement.ChaineSuper);
        await connexion.OpenAsync(_annulation);
        await using var transaction = await connexion.BeginTransactionAsync(_annulation);
        await using (var verrou = new NpgsqlCommand("SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended($1, 0))", connexion, transaction))
        {
            verrou.Parameters.AddWithValue("ledger.classement:" + bloque.Id.ToString("D"));
            await verrou.ExecuteNonQueryAsync(_annulation);
        }

        var compteBloque = await ConnecterAsync(bloque.IdClient);
        var comptes = new List<Guid>();
        foreach (var autre in autres)
        {
            comptes.Add(await ConnecterAsync(autre.IdClient));
        }

        await Outils.AttendreAsync(
            async () => (await Task.WhenAll(comptes.Select(PaiementsAsync))).Any(n => n == 1),
            description: "paiement d'un utilisateur d'une autre voie");
        (await PaiementsAsync(compteBloque)).ShouldBe(0);

        await transaction.RollbackAsync(_annulation);
        await Outils.AttendreAsync(async () => await PaiementsAsync(compteBloque) == 1, description: "paiement du débloqué");
        await Outils.AttendreAsync(
            async () => (await Task.WhenAll(comptes.Select(PaiementsAsync))).All(n => n == 1),
            description: "paiements de tous les utilisateurs");
    }

    // Utilisateur avec son client chez le fournisseur.
    private async Task<(Guid Id, string IdClient)> UtilisateurAsync()
    {
        var (_, sub, idClient) = await _ledger.Banque.UtilisateurAvecClientAsync();
        return (await _ledger.Banque.IdUtilisateurAsync(sub), idClient);
    }

    // Connecte une banque d'un compte et d'un paiement ; renvoie l'identifiant interne du compte.
    private async Task<Guid> ConnecterAsync(string idClient)
    {
        var compte = _ledger.Banque.SaltEdge.NouvelId();
        await _ledger.Banque.ConnecterAsync(idClient, d =>
        {
            d.Comptes.Add(new CompteFaux(compte, "Compte courant", "checking", "EUR"));
            d.Transactions.Add(new TransactionFausse(_ledger.Banque.SaltEdge.NouvelId(), compte, BanqueSimulee.AujourdhuiParis().AddDays(-3), -12m));
        });
        return await _ledger.Banque.IdCompteAsync(compte);
    }

    // Nombre de paiements du compte dans le Ledger.
    private async Task<long> PaiementsAsync(Guid idCompte) =>
        await environnement.ValeurAsync<long>("SELECT count(*) FROM ledger.paiement WHERE id_compte = $1", idCompte);
}
