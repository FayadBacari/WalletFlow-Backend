using Microsoft.EntityFrameworkCore;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.Banking.Contracts;
using WalletFlow.Banking.Domain;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using Wolverine.EntityFrameworkCore;

namespace WalletFlow.Banking.Infrastructure.Persistance;

// Transaction du module Banking.
public sealed class UniteDeTravailBanking(BankingDbContext contexte, IDbContextOutbox<BankingDbContext> outbox, IUtilisateurCourant utilisateur)
    : UniteDeTravail<BankingDbContext>(contexte, outbox, utilisateur), IUniteDeTravailBanking;

// Données Banking de l'utilisateur courant (filtres globaux + RLS).
public sealed class DepotBanking(UniteDeTravailBanking unite, SourceDonneesApi source, IUtilisateurCourant utilisateur) : IDepotBanking
{
    // Client de l'utilisateur.
    public async Task<ClientBancaire?> LireClientAsync(CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Clients.SingleOrDefaultAsync(annulation);

    // Insertion qui ne fait rien si le client existe déjà.
    public async Task<bool> AjouterClientSiAbsentAsync(ClientBancaire client, CancellationToken annulation)
    {
        var contexte = await unite.ContexteAsync(annulation);
        var lignes = await contexte.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO banking.client_bancaire (id_utilisateur, identifiant_fournisseur, identifiant_externe, cree_le)
            VALUES ({client.IdUtilisateur.Valeur}, {client.IdentifiantFournisseur}, {client.IdentifiantExterne}, {client.CreeLe})
            ON CONFLICT (id_utilisateur) DO NOTHING
            """,
            annulation);
        return lignes == 1;
    }

    // Supprime le client de l'utilisateur courant.
    public async Task SupprimerClientAsync(CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Clients.ExecuteDeleteAsync(annulation);

    // Connexions.
    public async Task<IReadOnlyList<Connexion>> LireConnexionsAsync(CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Connexions.ToListAsync(annulation);

    // Connexion par identifiant.
    public async Task<Connexion?> LireConnexionAsync(Guid idConnexion, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Connexions.SingleOrDefaultAsync(c => c.IdConnexion == idConnexion, annulation);

    // Relit la connexion en base.
    public async Task RelireConnexionAsync(Connexion connexion, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Entry(connexion).ReloadAsync(annulation);

    // Connexion par identifiant du fournisseur.
    public async Task<Connexion?> LireConnexionParFournisseurAsync(string identifiantFournisseur, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Connexions.SingleOrDefaultAsync(c => c.IdentifiantFournisseur == identifiantFournisseur, annulation);

    // Connexion à une banque.
    public async Task<Connexion?> LireConnexionParBanqueAsync(string codeBanque, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Connexions.SingleOrDefaultAsync(c => c.CodeBanque == codeBanque, annulation);

    // Ajoute une connexion (enregistrée à la validation).
    public void AjouterConnexion(Connexion connexion) => unite.Contexte.Connexions.Add(connexion);

    // Supprime une connexion ; la base supprime ses comptes (clé étrangère en cascade).
    public void SupprimerConnexion(Connexion connexion) => unite.Contexte.Connexions.Remove(connexion);

    // Comptes.
    public async Task<IReadOnlyList<Compte>> LireComptesAsync(Guid? idConnexion, CancellationToken annulation)
    {
        var comptes = (await unite.ContexteAsync(annulation)).Comptes.AsQueryable();
        if (idConnexion is { } id)
        {
            comptes = comptes.Where(c => c.IdConnexion == id);
        }

        return await comptes.ToListAsync(annulation);
    }

    // Ajoute un compte (enregistré à la validation).
    public void AjouterCompte(Compte compte) => unite.Contexte.Comptes.Add(compte);

    // Verrou consultatif de transaction sur les connexions de l'utilisateur, de même clé que celui du déclencheur.
    public async Task VerrouillerConnexionsAsync(CancellationToken annulation)
    {
        var cle = "banking.connexion:" + utilisateur.Id.Valeur.ToString("D");
        await (await unite.ContexteAsync(annulation)).Database
            .ExecuteSqlAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({cle}, 0))", annulation);
    }

    // Verrou de ligne exclusif : il bloque la vérification de clé étrangère d'un compte ajouté en même temps.
    public async Task VerrouillerConnexionAsync(Guid idConnexion, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Database
            .ExecuteSqlAsync($"SELECT 1 FROM banking.connexion WHERE id_connexion = {idConnexion} FOR UPDATE", annulation);

    // Bail libre ou expiré : il est pris. Sinon, la synchronisation en cours est priée de recommencer ; si elle
    // a rendu son bail entre les deux instructions, il est repris.
    public async Task<BailSynchro?> PrendreBailAsync(Guid idConnexion, TimeSpan duree, CancellationToken annulation)
    {
        var contexte = await unite.ContexteAsync(annulation);
        var secondes = duree.TotalSeconds;
        for (var essai = 0; essai < 3; essai++)
        {
            var pris = await contexte.Database.SqlQuery<DateTimeOffset>(
                $"""
                UPDATE banking.connexion
                SET synchro_bail_jusqu_au = now() + make_interval(secs => {secondes}), synchro_redemandee = false
                WHERE id_connexion = {idConnexion} AND (synchro_bail_jusqu_au IS NULL OR synchro_bail_jusqu_au < now())
                RETURNING synchro_bail_jusqu_au AS "Value"
                """).ToListAsync(annulation);
            if (pris.Count == 1)
            {
                return new BailSynchro(idConnexion, pris[0]);
            }

            var signalee = await contexte.Database.ExecuteSqlAsync(
                $"UPDATE banking.connexion SET synchro_redemandee = true WHERE id_connexion = {idConnexion} AND synchro_bail_jusqu_au >= now()",
                annulation);
            if (signalee == 1 || !await contexte.Connexions.AnyAsync(c => c.IdConnexion == idConnexion, annulation))
            {
                return null;
            }
        }

        return null;
    }

    // Reprend le bail d'une synchronisation redemandée dont le détenteur ne l'a pas faite.
    public async Task<RepriseBail> ReprendreBailAsync(Guid idConnexion, TimeSpan duree, CancellationToken annulation)
    {
        var contexte = await unite.ContexteAsync(annulation);
        var secondes = duree.TotalSeconds;
        var pris = await contexte.Database.SqlQuery<DateTimeOffset>(
            $"""
            UPDATE banking.connexion
            SET synchro_bail_jusqu_au = now() + make_interval(secs => {secondes}), synchro_redemandee = false
            WHERE id_connexion = {idConnexion} AND synchro_redemandee
              AND (synchro_bail_jusqu_au IS NULL OR synchro_bail_jusqu_au < now())
            RETURNING synchro_bail_jusqu_au AS "Value"
            """).ToListAsync(annulation);
        if (pris.Count == 1)
        {
            return new RepriseBail(new BailSynchro(idConnexion, pris[0]), false);
        }

        var redemandee = await contexte.Database.SqlQuery<bool>(
            $"SELECT synchro_redemandee AS \"Value\" FROM banking.connexion WHERE id_connexion = {idConnexion}").ToListAsync(annulation);
        return new RepriseBail(null, redemandee is [true]);
    }

    // Prolonge le bail encore détenu.
    public async Task<BailSynchro?> ProlongerBailAsync(BailSynchro bail, TimeSpan duree, CancellationToken annulation)
    {
        var contexte = await unite.ContexteAsync(annulation);
        var secondes = duree.TotalSeconds;
        var prolonge = await contexte.Database.SqlQuery<DateTimeOffset>(
            $"""
            UPDATE banking.connexion SET synchro_bail_jusqu_au = now() + make_interval(secs => {secondes})
            WHERE id_connexion = {bail.IdConnexion} AND synchro_bail_jusqu_au = {bail.Jeton}
            RETURNING synchro_bail_jusqu_au AS "Value"
            """).ToListAsync(annulation);
        return prolonge.Count == 1 ? bail with { Jeton = prolonge[0] } : null;
    }

    // Rend le bail, sauf si une synchronisation a été redemandée : il est alors prolongé pour un nouveau passage.
    public async Task<BailSynchro?> RendreBailAsync(BailSynchro bail, TimeSpan duree, CancellationToken annulation)
    {
        var contexte = await unite.ContexteAsync(annulation);
        var rendu = await contexte.Database.ExecuteSqlAsync(
            $"""
            UPDATE banking.connexion SET synchro_bail_jusqu_au = NULL
            WHERE id_connexion = {bail.IdConnexion} AND synchro_bail_jusqu_au = {bail.Jeton} AND NOT synchro_redemandee
            """,
            annulation);
        if (rendu == 1)
        {
            return null;
        }

        var secondes = duree.TotalSeconds;
        var relance = await contexte.Database.SqlQuery<DateTimeOffset>(
            $"""
            UPDATE banking.connexion SET synchro_bail_jusqu_au = now() + make_interval(secs => {secondes}), synchro_redemandee = false
            WHERE id_connexion = {bail.IdConnexion} AND synchro_bail_jusqu_au = {bail.Jeton}
            RETURNING synchro_bail_jusqu_au AS "Value"
            """).ToListAsync(annulation);
        return relance.Count == 1 ? bail with { Jeton = relance[0] } : null;
    }

    // Rend le bail sur une connexion à part, dans sa propre transaction, au nom de l'utilisateur courant (RLS).
    public async Task AbandonnerBailAsync(BailSynchro bail, CancellationToken annulation)
    {
        await using var connexion = await source.Source.OpenConnectionAsync(annulation);
        await using var transaction = await connexion.BeginTransactionAsync(annulation);
        await using var lot = new Npgsql.NpgsqlBatch(connexion, transaction);
        var contexte = new Npgsql.NpgsqlBatchCommand("SELECT pg_catalog.set_config('app.utilisateur_id', $1, true)");
        contexte.Parameters.AddWithValue(utilisateur.Id.Valeur.ToString("D"));
        var rendu = new Npgsql.NpgsqlBatchCommand(
            "UPDATE banking.connexion SET synchro_bail_jusqu_au = NULL WHERE id_connexion = $1 AND synchro_bail_jusqu_au = $2");
        rendu.Parameters.AddWithValue(bail.IdConnexion);
        rendu.Parameters.AddWithValue(bail.Jeton);
        lot.BatchCommands.Add(contexte);
        lot.BatchCommands.Add(rendu);
        await lot.ExecuteNonQueryAsync(annulation);
        await transaction.CommitAsync(annulation);
    }
}

// Accès système : rattacher un callback à son utilisateur, répartir la vérification quotidienne.
public sealed class RegistreBanking(SourceDonneesSysteme source) : IRegistreBanking
{
    // Utilisateur d'un client du fournisseur.
    public async Task<Guid?> TrouverUtilisateurAsync(string idClient, CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand(
            "SELECT id_utilisateur FROM banking.client_bancaire WHERE identifiant_fournisseur = $1");
        commande.Parameters.AddWithValue(idClient);
        return await commande.ExecuteScalarAsync(annulation) as Guid?;
    }

    // Toutes les connexions, lues d'un coup pour rendre aussitôt la connexion à la base.
    public async Task<IReadOnlyList<(Guid IdUtilisateur, Guid IdConnexion)>> LireConnexionsAsync(CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand("SELECT id_utilisateur, id_connexion FROM banking.connexion ORDER BY id_connexion");
        await using var lecteur = await commande.ExecuteReaderAsync(annulation);
        var connexions = new List<(Guid IdUtilisateur, Guid IdConnexion)>();
        while (await lecteur.ReadAsync(annulation))
        {
            connexions.Add((lecteur.GetGuid(0), lecteur.GetGuid(1)));
        }

        return connexions;
    }
}

// Existence d'une connexion de l'utilisateur courant, pour les autres modules.
public sealed class ConnexionsBancaires(UniteDeTravailBanking unite) : IConnexionsBancaires
{
    // Vrai si la connexion existe.
    public async Task<bool> ExisteAsync(Guid idConnexion, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Connexions.AnyAsync(c => c.IdConnexion == idConnexion, annulation);
}

// Existence d'un compte de l'utilisateur courant, pour les autres modules.
public sealed class ComptesBancaires(UniteDeTravailBanking unite) : IComptesBancaires
{
    // Vrai si le compte existe encore.
    public async Task<bool> ExisteAsync(Guid idCompte, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Comptes.AnyAsync(c => c.IdCompte == idCompte, annulation);
}
