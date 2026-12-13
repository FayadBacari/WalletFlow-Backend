using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Ledger.Contracts;

// Débit comptabilisé, vu par la détection des abonnements (RG-ABO-01, RG-ABO-02) : montant positif, dans la
// devise d'origine quand elle existe.
public sealed record DebitEnregistre(
    Guid IdPaiement,
    string CleMarchand,
    string NomMarchand,
    DateOnly DateOperation,
    decimal Montant,
    string Devise,
    DateTimeOffset ImporteLe);

// Nouveaux débits comptabilisés d'un utilisateur. PremierImport : importés pendant le premier import d'une
// connexion (RG-ALE-03).
public sealed record PaiementsEnregistres(Guid IdUtilisateur, bool PremierImport, IReadOnlyList<DebitEnregistre> Debits) : IMessageUtilisateur;

// Paiements supprimés avec leur connexion (RG-CNX-09).
public sealed record PaiementsSupprimes(Guid IdUtilisateur, IReadOnlyList<Guid> IdPaiements) : IMessageUtilisateur;

// Lecture des débits comptabilisés de l'utilisateur courant, pour la détection des abonnements.
public interface IHistoriqueDebits
{
    // Débits des marchands donnés, depuis la date donnée, du plus ancien au plus récent.
    Task<IReadOnlyList<DebitEnregistre>> LireAsync(IReadOnlyCollection<string> clesMarchand, DateOnly depuis, CancellationToken annulation);
}
