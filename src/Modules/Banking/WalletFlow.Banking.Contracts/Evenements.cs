using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Banking.Contracts;

// Paiement tel que la banque le fournit, traduit hors de tout format du fournisseur (ADR 0004, RG-SYN-04).
public sealed record PaiementBancaire(
    string Identifiant,
    DateOnly DateOperation,
    decimal Montant,
    string Devise,
    string Libelle,
    string? IdentifiantMarchand,
    decimal? MontantOrigine,
    string? DeviseOrigine,
    string? CategorieFournisseur,
    string? CodeMcc,
    bool EnAttente);

// Paiements lus pour un compte, par paquets de 500 au plus, dans l'ordre de la lecture. Le dernier paquet
// d'une lecture porte aussi la liste complète des paiements encore en attente : ceux qui n'y sont plus ont
// disparu ou sont devenus comptabilisés (RG-SYN-06). PremierImport : lecture du premier import (RG-ALE-03).
public sealed record PaiementsRecus(
    Guid IdUtilisateur,
    Guid IdConnexion,
    Guid IdCompte,
    bool PremierImport,
    IReadOnlyList<PaiementBancaire> Comptabilises,
    IReadOnlyList<PaiementBancaire>? EnAttente) : IMessageUtilisateur;

// Connexion supprimée par l'utilisateur : ses comptes et leurs paiements disparaissent (RG-CNX-09).
public sealed record ConnexionSupprimee(Guid IdUtilisateur, Guid IdConnexion, IReadOnlyList<Guid> IdComptes) : IMessageUtilisateur;

// Le consentement d'une connexion finit dans 7 jours (RG-ALE-05).
public sealed record ConsentementBientotExpire(Guid IdUtilisateur, Guid IdConnexion, string NomBanque, DateOnly FinConsentement) : IMessageUtilisateur;

// Le consentement d'une connexion est arrivé à sa fin ou a été révoqué (RG-CNX-07, RG-ALE-05).
public sealed record ConsentementExpire(Guid IdUtilisateur, Guid IdConnexion, string NomBanque, DateOnly FinConsentement) : IMessageUtilisateur;

// Une connexion est passée en erreur après 3 jours d'échecs (RG-SYN-08, RG-ALE-05).
public sealed record ConnexionEnErreur(Guid IdUtilisateur, Guid IdConnexion, string NomBanque, DateOnly Le) : IMessageUtilisateur;

// Lecture des connexions de l'utilisateur courant par les autres modules.
public interface IConnexionsBancaires
{
    // Vrai si la connexion existe encore (RG-CNX-09).
    Task<bool> ExisteAsync(Guid idConnexion, CancellationToken annulation);
}

// Lecture des comptes de l'utilisateur courant par les autres modules.
public interface IComptesBancaires
{
    // Vrai si le compte existe encore (il disparaît avec sa connexion, RG-CNX-09).
    Task<bool> ExisteAsync(Guid idCompte, CancellationToken annulation);
}
