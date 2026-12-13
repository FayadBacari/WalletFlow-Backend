namespace WalletFlow.Banking.Application.Ports;

// Fournisseur bancaire vu par l'application (ADR 0004) : quelques opérations, des types neutres.
// Une panne ou un refus inattendu lève ServiceExterneIndisponibleException.
public interface IFournisseurBancaire
{
    // Crée le client de l'utilisateur, connu du fournisseur par un identifiant opaque (RG-CNX-02).
    Task<string> CreerClientAsync(Guid identifiantExterne, CancellationToken annulation);

    // Supprime le client et tout ce que le fournisseur garde de lui ; absent : rien à faire.
    Task SupprimerClientAsync(string idClient, CancellationToken annulation);

    // Ouvre l'écran du fournisseur pour connecter une banque (RG-CNX-01, RG-SYN-01).
    Task<SessionConnexion> OuvrirConnexionAsync(string idClient, string? codeBanque, DateOnly historiqueDepuis, CancellationToken annulation);

    // Ouvre l'écran du fournisseur pour renouveler le consentement d'une connexion (RG-CNX-08).
    Task<SessionConnexion> RenouvelerConnexionAsync(string idConnexion, DateOnly historiqueDepuis, CancellationToken annulation);

    // Demande une actualisation sans l'utilisateur (RG-SYN-03) ; trop tôt : la date possible.
    Task<ResultatActualisation> ActualiserAsync(string idConnexion, CancellationToken annulation);

    // État de la connexion chez le fournisseur ; null si elle n'existe plus.
    Task<ConnexionFournisseur?> LireConnexionAsync(string idConnexion, CancellationToken annulation);

    // Consentement d'une connexion ; null s'il est introuvable.
    Task<ConsentementFournisseur?> LireConsentementAsync(string idConsentement, string idConnexion, CancellationToken annulation);

    // Comptes d'une connexion.
    Task<IReadOnlyList<CompteFournisseur>> LireComptesAsync(string idConnexion, CancellationToken annulation);

    // Paiements d'un compte : comptabilisés à partir d'un identifiant, ou tous ceux en attente.
    IAsyncEnumerable<TransactionFournisseur> LireTransactionsAsync(
        string idConnexion,
        string idCompte,
        string? depuisIdentifiant,
        bool enAttente,
        CancellationToken annulation);

    // Supprime la connexion chez le fournisseur, ce qui révoque le consentement (RG-CNX-09) ; absente : rien à faire.
    Task SupprimerConnexionAsync(string idConnexion, CancellationToken annulation);
}

// Écran du fournisseur à ouvrir, valable jusqu'à sa date d'expiration.
public sealed record SessionConnexion(Uri Url, DateTimeOffset ExpireLe);

// Résultat d'une demande d'actualisation.
public sealed record ResultatActualisation(bool Acceptee, DateTimeOffset? PossibleLe);

// Connexion chez le fournisseur : seuls les champs utiles, jamais l'identité du titulaire (RG-CNX-01).
public sealed record ConnexionFournisseur(
    string Id,
    string IdClient,
    string CodeBanque,
    string NomBanque,
    bool Active,
    DateTimeOffset? ActualisationPossibleLe,
    string? IdConsentement,
    bool DerniereTentativeTerminee,
    bool DerniereTentativeEchouee);

// Consentement : actif ou non, et sa date de fin.
public sealed record ConsentementFournisseur(bool Actif, DateTimeOffset? ExpireLe);

// Compte chez le fournisseur : jamais son solde ni son titulaire (RG-CNX-01).
public sealed record CompteFournisseur(string Id, string Nom, string? Nature, string Devise);

// Paiement chez le fournisseur, déjà converti en types exacts.
public sealed record TransactionFournisseur(
    string Id,
    bool EnAttente,
    bool Doublon,
    DateOnly DateOperation,
    decimal Montant,
    string Devise,
    string Libelle,
    string? Categorie,
    string? IdentifiantMarchand,
    string? CodeMcc,
    decimal? MontantOrigine,
    string? DeviseOrigine);
