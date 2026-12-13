using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Subscriptions.Contracts;

// Prélèvement en double sur un abonnement (RG-ALE-01).
public sealed record DoublonDetecte(
    Guid IdUtilisateur,
    Guid IdAbonnement,
    string NomAbonnement,
    Guid IdPaiementPrecedent,
    DateOnly DatePrecedente,
    decimal MontantPrecedent,
    Guid IdPaiement,
    DateOnly Date,
    decimal Montant,
    string Devise) : IMessageUtilisateur;

// Hausse de prix d'un abonnement (RG-ALE-02).
public sealed record HausseDePrixDetectee(
    Guid IdUtilisateur,
    Guid IdAbonnement,
    string NomAbonnement,
    decimal MontantPrecedent,
    Guid IdPaiement,
    DateOnly Date,
    decimal Montant,
    string Devise) : IMessageUtilisateur;

// Abonnements supprimés avec leurs derniers prélèvements (connexion supprimée, RG-CNX-09).
public sealed record AbonnementsSupprimes(Guid IdUtilisateur, IReadOnlyList<Guid> IdAbonnements) : IMessageUtilisateur;

// Lecture des abonnements de l'utilisateur courant par les autres modules.
public interface IAbonnements
{
    // Vrai si l'abonnement existe encore (il disparaît avec ses derniers prélèvements, RG-CNX-09).
    Task<bool> ExisteAsync(Guid idAbonnement, CancellationToken annulation);
}
