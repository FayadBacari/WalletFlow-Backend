using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.Application.Ports;

// Transaction du module Subscriptions.
public interface IUniteDeTravailSubscriptions : IUniteDeTravail;

// Accès système (sans utilisateur courant) : répartir le recalcul quotidien de l'activité (RG-ABO-07).
public interface IRegistreSubscriptions
{
    // Utilisateurs qui ont au moins un abonnement actif : seuls les leurs peuvent passer à « terminé ».
    Task<IReadOnlyList<Guid>> LireUtilisateursActifsAsync(CancellationToken annulation);
}

// Abonnements et prélèvements de l'utilisateur courant.
public interface IDepotSubscriptions
{
    // Un seul traitement des abonnements de l'utilisateur à la fois, attendu jusqu'à la fin de l'autre.
    Task VerrouillerAsync(CancellationToken annulation);

    // Abonnements de l'utilisateur.
    Task<IReadOnlyList<Abonnement>> LireTousAsync(CancellationToken annulation);

    // Abonnements des marchands donnés.
    Task<IReadOnlyList<Abonnement>> LireParMarchandsAsync(IReadOnlyCollection<string> clesMarchand, CancellationToken annulation);

    // Un abonnement.
    Task<Abonnement?> LireAsync(Guid idAbonnement, CancellationToken annulation);

    // Prélèvements des abonnements donnés.
    Task<IReadOnlyList<Prelevement>> LirePrelevementsAsync(IReadOnlyCollection<Guid> idAbonnements, CancellationToken annulation);

    // Prélèvements des paiements donnés, déjà rattachés à un abonnement.
    Task<IReadOnlyList<Prelevement>> LirePrelevementsDesPaiementsAsync(IReadOnlyCollection<Guid> idPaiements, CancellationToken annulation);

    // Ajoute un abonnement.
    void Ajouter(Abonnement abonnement);

    // Ajoute un prélèvement.
    void Ajouter(Prelevement prelevement);

    // Supprime un abonnement (ses prélèvements partent avec lui).
    void Supprimer(Abonnement abonnement);

    // Supprime un prélèvement.
    void Supprimer(Prelevement prelevement);

    // Supprime tous les abonnements de l'utilisateur (RG-RGPD-02).
    Task SupprimerToutAsync(CancellationToken annulation);
}
