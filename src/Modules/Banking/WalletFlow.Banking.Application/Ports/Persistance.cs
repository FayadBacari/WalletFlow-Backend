using WalletFlow.Banking.Domain;
using WalletFlow.BuildingBlocks.Application;

namespace WalletFlow.Banking.Application.Ports;

// Transaction du module Banking.
public interface IUniteDeTravailBanking : IUniteDeTravail;

// Bail de synchronisation d'une connexion : la date de fin posée par la base sert de jeton à son détenteur.
public sealed record BailSynchro(Guid IdConnexion, DateTimeOffset Jeton);

// Reprise d'un bail par une relance : le bail repris, ou l'indication qu'une synchronisation est toujours
// redemandée alors qu'une autre tient encore le bail.
public sealed record RepriseBail(BailSynchro? Bail, bool ToujoursRedemandee);

// Données Banking de l'utilisateur courant.
public interface IDepotBanking
{
    // Client de l'utilisateur chez le fournisseur, ou null.
    Task<ClientBancaire?> LireClientAsync(CancellationToken annulation);

    // Enregistre le client s'il n'existe pas encore ; faux si une requête concurrente l'a créé avant.
    Task<bool> AjouterClientSiAbsentAsync(ClientBancaire client, CancellationToken annulation);

    // Supprime le client.
    Task SupprimerClientAsync(CancellationToken annulation);

    // Connexions de l'utilisateur.
    Task<IReadOnlyList<Connexion>> LireConnexionsAsync(CancellationToken annulation);

    // Connexion par son identifiant.
    Task<Connexion?> LireConnexionAsync(Guid idConnexion, CancellationToken annulation);

    // Relit en base une connexion déjà chargée, en écrasant les valeurs gardées en mémoire.
    Task RelireConnexionAsync(Connexion connexion, CancellationToken annulation);

    // Connexion par l'identifiant du fournisseur.
    Task<Connexion?> LireConnexionParFournisseurAsync(string identifiantFournisseur, CancellationToken annulation);

    // Connexion à une banque donnée (RG-CNX-05).
    Task<Connexion?> LireConnexionParBanqueAsync(string codeBanque, CancellationToken annulation);

    // Ajoute une connexion.
    void AjouterConnexion(Connexion connexion);

    // Supprime une connexion et ses comptes.
    void SupprimerConnexion(Connexion connexion);

    // Verrou des connexions de l'utilisateur, celui que prend aussi le déclencheur de limite : deux créations
    // simultanées voient chacune le résultat de l'autre (RG-CNX-03, RG-CNX-05).
    Task VerrouillerConnexionsAsync(CancellationToken annulation);

    // Verrouille la ligne de la connexion jusqu'à la fin de la transaction : aucun compte ne peut plus lui être
    // ajouté, et ceux lus ensuite sont tous ceux qu'elle a.
    Task VerrouillerConnexionAsync(Guid idConnexion, CancellationToken annulation);

    // Comptes de l'utilisateur, ou d'une connexion.
    Task<IReadOnlyList<Compte>> LireComptesAsync(Guid? idConnexion, CancellationToken annulation);

    // Ajoute un compte.
    void AjouterCompte(Compte compte);

    // Prend le bail de synchronisation de la connexion pour la durée donnée. Null si une autre synchronisation
    // le tient : elle est alors priée de recommencer une fois finie, et aucun signal n'est perdu.
    Task<BailSynchro?> PrendreBailAsync(Guid idConnexion, TimeSpan duree, CancellationToken annulation);

    // Reprend le bail pour une relance, seulement si une synchronisation est encore redemandée et que le bail
    // est libre ou expiré (son détenteur s'est arrêté sans la faire).
    Task<RepriseBail> ReprendreBailAsync(Guid idConnexion, TimeSpan duree, CancellationToken annulation);

    // Prolonge le bail ; null s'il a été perdu (connexion supprimée, ou bail expiré puis repris par une autre).
    Task<BailSynchro?> ProlongerBailAsync(BailSynchro bail, TimeSpan duree, CancellationToken annulation);

    // Rend le bail à la fin d'une synchronisation réussie. Si une synchronisation a été redemandée entre-temps,
    // le bail est gardé et prolongé : le nouveau bail est renvoyé pour un nouveau passage.
    Task<BailSynchro?> RendreBailAsync(BailSynchro bail, TimeSpan duree, CancellationToken annulation);

    // Rend le bail après un échec ou une interruption, hors de la transaction en cours (qui peut être perdue),
    // pour qu'une reprise puisse le prendre aussitôt. Une synchronisation redemandée le reste.
    Task AbandonnerBailAsync(BailSynchro bail, CancellationToken annulation);
}

// Accès système (sans utilisateur courant) : rattacher un callback et répartir la vérification quotidienne.
public interface IRegistreBanking
{
    // Utilisateur d'un client du fournisseur, ou null s'il est inconnu.
    Task<Guid?> TrouverUtilisateurAsync(string idClient, CancellationToken annulation);

    // Toutes les connexions, avec leur utilisateur.
    Task<IReadOnlyList<(Guid IdUtilisateur, Guid IdConnexion)>> LireConnexionsAsync(CancellationToken annulation);
}

// Réglages métier du module.
public sealed class OptionsBanking
{
    public const string Section = "Banking";

    // Historique demandé à la banque (RG-SYN-01).
    public int MoisHistorique { get; set; } = 24;
}
