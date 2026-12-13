using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Domain;
using Wolverine.EntityFrameworkCore;

namespace WalletFlow.Notifications.Infrastructure.Persistance;

// Transaction du module Notifications.
public sealed class UniteDeTravailNotifications(NotificationsDbContext contexte, IDbContextOutbox<NotificationsDbContext> outbox, IUtilisateurCourant utilisateur)
    : UniteDeTravail<NotificationsDbContext>(contexte, outbox, utilisateur), IUniteDeTravailNotifications;

// Alertes de l'utilisateur courant (filtres globaux + RLS).
public sealed class DepotNotifications(UniteDeTravailNotifications unite, IUtilisateurCourant utilisateur) : IDepotNotifications
{
    // Verrou consultatif de transaction par utilisateur, attendu s'il est pris.
    public async Task VerrouillerAsync(CancellationToken annulation)
    {
        var cle = "notifications.utilisateur:" + utilisateur.Id.Valeur.ToString("D");
        await (await Contexte(annulation)).Database
            .ExecuteSqlAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({cle}, 0))", annulation);
    }

    // INSERT … ON CONFLICT DO NOTHING sur (utilisateur, événement) : une alerte par événement, même sous concurrence.
    public async Task<bool> AjouterSiNouvelleAsync(Alerte alerte, CancellationToken annulation)
    {
        var contexte = await Contexte(annulation);
        var type = NotificationsDbContext.TypeEnTexte(alerte.Type);
        var devise = alerte.Devise?.Code;
        var lignes = await contexte.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO notifications.alerte (id_alerte, id_utilisateur, id_abonnement, id_connexion, type, cle_evenement, nom_sujet,
                montant_precedent, montant, devise, date_precedente, date_evenement, cree_le)
            VALUES ({alerte.IdAlerte}, {alerte.IdUtilisateur.Valeur}, {alerte.IdAbonnement}, {alerte.IdConnexion}, {type}, {alerte.CleEvenement}, {alerte.NomSujet},
                {alerte.MontantPrecedent}, {alerte.Montant}, {devise}, {alerte.DatePrecedente}, {alerte.DateEvenement}, {alerte.CreeLe})
            ON CONFLICT (id_utilisateur, cle_evenement) DO NOTHING
            """,
            annulation);
        return lignes == 1;
    }

    // Une alerte.
    public async Task<Alerte?> LireAsync(Guid idAlerte, CancellationToken annulation) =>
        await (await Contexte(annulation)).Alertes.SingleOrDefaultAsync(a => a.IdAlerte == idAlerte, annulation);

    // Supprime une alerte.
    public void Supprimer(Alerte alerte) => unite.Contexte.Alertes.Remove(alerte);

    // Supprime les alertes des abonnements donnés.
    public async Task SupprimerParAbonnementsAsync(IReadOnlyCollection<Guid> idAbonnements, CancellationToken annulation) =>
        await (await Contexte(annulation)).Alertes
            .Where(a => a.IdAbonnement != null && idAbonnements.Contains(a.IdAbonnement.Value))
            .ExecuteDeleteAsync(annulation);

    // Supprime les alertes d'une connexion.
    public async Task SupprimerParConnexionAsync(Guid idConnexion, CancellationToken annulation) =>
        await (await Contexte(annulation)).Alertes.Where(a => a.IdConnexion == idConnexion).ExecuteDeleteAsync(annulation);

    // Supprime toutes les alertes de l'utilisateur.
    public async Task SupprimerToutAsync(CancellationToken annulation) =>
        await (await Contexte(annulation)).Alertes.ExecuteDeleteAsync(annulation);

    // Contexte dans la transaction de l'utilisateur courant.
    private ValueTask<NotificationsDbContext> Contexte(CancellationToken annulation) => unite.ContexteAsync(annulation);
}

// Lectures des alertes de l'utilisateur courant, sans suivi des entités.
public sealed class RequetesNotifications(UniteDeTravailNotifications unite) : IRequetesNotifications
{
    // Page d'alertes par curseur (date de création décroissante, puis identifiant) et nombre de non lues.
    // La borne « date <= curseur » sert de condition d'index : une page ancienne coûte autant que la première.
    public async Task<(IReadOnlyList<Alerte> Alertes, int NonLues)> ListerAsync(bool nonLuesSeulement, (DateTimeOffset CreeLe, Guid Id)? apres, int taille, CancellationToken annulation)
    {
        var alertes = (await unite.ContexteAsync(annulation)).Alertes.AsNoTracking();
        var nonLues = await alertes.CountAsync(a => a.LueLe == null, annulation);
        var requete = nonLuesSeulement ? alertes.Where(a => a.LueLe == null) : alertes;
        if (apres is { } curseur)
        {
            requete = requete.Where(a => a.CreeLe <= curseur.CreeLe && (a.CreeLe < curseur.CreeLe || a.IdAlerte < curseur.Id));
        }

        var page = await requete.OrderByDescending(a => a.CreeLe).ThenByDescending(a => a.IdAlerte).Take(taille).ToListAsync(annulation);
        return (page, nonLues);
    }

    // Toutes les alertes, des plus récentes aux plus anciennes.
    public async Task<IReadOnlyList<Alerte>> ToutesAsync(CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Alertes.AsNoTracking()
            .OrderByDescending(a => a.CreeLe).ThenByDescending(a => a.IdAlerte)
            .ToListAsync(annulation);
}

// Purge avec le rôle walletflow_systeme, autorisé par le MPD à lire et supprimer les alertes, par lots.
public sealed class PurgeAlertes(SourceDonneesSysteme source) : IPurgeAlertes
{
    private const int Lot = 5000;

    // Supprime par lots les alertes créées avant la date donnée.
    public async Task<int> PurgerAsync(DateTimeOffset avant, CancellationToken annulation)
    {
        var total = 0;
        int lignes;
        do
        {
            await using var commande = source.Source.CreateCommand(
                "DELETE FROM notifications.alerte WHERE id_alerte IN (SELECT id_alerte FROM notifications.alerte WHERE cree_le < $1 LIMIT " + Lot + ")");
            commande.Parameters.AddWithValue(avant);
            lignes = await commande.ExecuteNonQueryAsync(annulation);
            total += lignes;
        }
        while (lignes == Lot);

        return total;
    }
}
