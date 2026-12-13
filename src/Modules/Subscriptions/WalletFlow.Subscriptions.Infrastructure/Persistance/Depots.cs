using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Subscriptions.Application.Ports;
using WalletFlow.Subscriptions.Contracts;
using WalletFlow.Subscriptions.Domain;
using Wolverine.EntityFrameworkCore;

namespace WalletFlow.Subscriptions.Infrastructure.Persistance;

// Transaction du module Subscriptions.
public sealed class UniteDeTravailSubscriptions(SubscriptionsDbContext contexte, IDbContextOutbox<SubscriptionsDbContext> outbox, IUtilisateurCourant utilisateur)
    : UniteDeTravail<SubscriptionsDbContext>(contexte, outbox, utilisateur), IUniteDeTravailSubscriptions;

// Abonnements de l'utilisateur courant (filtres globaux + RLS).
public sealed class DepotSubscriptions(UniteDeTravailSubscriptions unite, IUtilisateurCourant utilisateur) : IDepotSubscriptions
{
    // Verrou consultatif de transaction par utilisateur, attendu s'il est pris.
    public async Task VerrouillerAsync(CancellationToken annulation)
    {
        var cle = "subscriptions.utilisateur:" + utilisateur.Id.Valeur.ToString("D");
        await (await Contexte(annulation)).Database
            .ExecuteSqlAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({cle}, 0))", annulation);
    }

    // Abonnements de l'utilisateur.
    public async Task<IReadOnlyList<Abonnement>> LireTousAsync(CancellationToken annulation) =>
        await (await Contexte(annulation)).Abonnements.ToListAsync(annulation);

    // Abonnements des marchands donnés.
    public async Task<IReadOnlyList<Abonnement>> LireParMarchandsAsync(IReadOnlyCollection<string> clesMarchand, CancellationToken annulation) =>
        await (await Contexte(annulation)).Abonnements.Where(a => clesMarchand.Contains(a.CleMarchand)).ToListAsync(annulation);

    // Un abonnement.
    public async Task<Abonnement?> LireAsync(Guid idAbonnement, CancellationToken annulation) =>
        await (await Contexte(annulation)).Abonnements.SingleOrDefaultAsync(a => a.IdAbonnement == idAbonnement, annulation);

    // Prélèvements des abonnements donnés.
    public async Task<IReadOnlyList<Prelevement>> LirePrelevementsAsync(IReadOnlyCollection<Guid> idAbonnements, CancellationToken annulation) =>
        idAbonnements.Count == 0
            ? []
            : await (await Contexte(annulation)).Prelevements.Where(p => idAbonnements.Contains(p.IdAbonnement)).ToListAsync(annulation);

    // Prélèvements des paiements donnés.
    public async Task<IReadOnlyList<Prelevement>> LirePrelevementsDesPaiementsAsync(IReadOnlyCollection<Guid> idPaiements, CancellationToken annulation) =>
        idPaiements.Count == 0
            ? []
            : await (await Contexte(annulation)).Prelevements.Where(p => idPaiements.Contains(p.IdPaiement)).ToListAsync(annulation);

    // Ajoute un abonnement.
    public void Ajouter(Abonnement abonnement) => unite.Contexte.Abonnements.Add(abonnement);

    // Ajoute un prélèvement.
    public void Ajouter(Prelevement prelevement) => unite.Contexte.Prelevements.Add(prelevement);

    // Supprime un abonnement ; la base supprime ses prélèvements (ON DELETE CASCADE).
    public void Supprimer(Abonnement abonnement) => unite.Contexte.Abonnements.Remove(abonnement);

    // Supprime un prélèvement.
    public void Supprimer(Prelevement prelevement) => unite.Contexte.Prelevements.Remove(prelevement);

    // Supprime tous les abonnements de l'utilisateur et leurs prélèvements.
    public async Task SupprimerToutAsync(CancellationToken annulation) =>
        await (await Contexte(annulation)).Abonnements.ExecuteDeleteAsync(annulation);

    // Contexte dans la transaction de l'utilisateur courant.
    private ValueTask<SubscriptionsDbContext> Contexte(CancellationToken annulation) => unite.ContexteAsync(annulation);
}

// Existence d'un abonnement de l'utilisateur courant, pour les autres modules.
public sealed class Abonnements(UniteDeTravailSubscriptions unite) : IAbonnements
{
    // Vrai si l'abonnement existe.
    public async Task<bool> ExisteAsync(Guid idAbonnement, CancellationToken annulation) =>
        await (await unite.ContexteAsync(annulation)).Abonnements.AnyAsync(a => a.IdAbonnement == idAbonnement, annulation);
}

// Accès système, avec le rôle walletflow_systeme qui ne lit que l'utilisateur et l'activité des abonnements.
public sealed class RegistreSubscriptions(SourceDonneesSysteme source) : IRegistreSubscriptions
{
    // Utilisateurs qui ont au moins un abonnement actif, lus d'un coup pour rendre aussitôt la connexion.
    public async Task<IReadOnlyList<Guid>> LireUtilisateursActifsAsync(CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand(
            "SELECT DISTINCT id_utilisateur FROM subscriptions.abonnement WHERE activite = 'actif' ORDER BY id_utilisateur");
        await using var lecteur = await commande.ExecuteReaderAsync(annulation);
        var utilisateurs = new List<Guid>();
        while (await lecteur.ReadAsync(annulation))
        {
            utilisateurs.Add(lecteur.GetGuid(0));
        }

        return utilisateurs;
    }
}
