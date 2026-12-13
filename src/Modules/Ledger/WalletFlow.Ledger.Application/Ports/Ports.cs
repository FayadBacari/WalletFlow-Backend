using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.Application.Ports;

// Transaction du module Ledger.
public interface IUniteDeTravailLedger : IUniteDeTravail;

// Données Ledger de l'utilisateur courant (catégories système comprises).
public interface IDepotLedger
{
    // Catégories système et de l'utilisateur.
    Task<IReadOnlyList<Categorie>> LireCategoriesAsync(CancellationToken annulation);

    // Catégorie visible (système ou de l'utilisateur).
    Task<Categorie?> LireCategorieAsync(Guid idCategorie, CancellationToken annulation);

    // Identifiants des catégories système, par code.
    Task<IReadOnlyDictionary<string, Guid>> LireCategoriesSystemeAsync(CancellationToken annulation);

    // Vrai si une catégorie système porte ce nom, comparé comme la base le compare (sans majuscules ni
    // accents, collation ICU) : la base reste seule juge (RG-CAT-04).
    Task<bool> NomSystemeAsync(string nom, CancellationToken annulation);

    // Vrai si une autre catégorie de même parent porte déjà ce nom (sans tenir compte des majuscules ni des accents).
    Task<bool> NomPrisAsync(string nom, Guid? idParent, Guid? sauf, CancellationToken annulation);

    // Vrai si la catégorie a des sous-catégories.
    Task<bool> ASousCategoriesAsync(Guid idCategorie, CancellationToken annulation);

    // Ajoute une catégorie.
    void AjouterCategorie(Categorie categorie);

    // Supprime une catégorie.
    void SupprimerCategorie(Categorie categorie);

    // Fait passer paiements, règles et choix gardés d'une catégorie à une autre (RG-CAT-07).
    Task RemplacerCategorieAsync(Guid ancienne, Guid nouvelle, DateTimeOffset maintenant, CancellationToken annulation);

    // Paiement de l'utilisateur.
    Task<Paiement?> LirePaiementAsync(Guid idPaiement, CancellationToken annulation);

    // Paiements d'un compte parmi les identifiants du fournisseur donnés.
    Task<IReadOnlyList<Paiement>> LirePaiementsAsync(Guid idCompte, IReadOnlyCollection<string> identifiants, CancellationToken annulation);

    // Paiements en attente d'un compte.
    Task<IReadOnlyList<Paiement>> LireEnAttenteAsync(Guid idCompte, CancellationToken annulation);

    // Paiements comptabilisés d'un compte importés depuis la date donnée.
    Task<IReadOnlyList<Paiement>> LireComptabilisesImportesDepuisAsync(Guid idCompte, DateTimeOffset depuis, CancellationToken annulation);

    // Paiements classés par la règle d'un marchand.
    Task<IReadOnlyList<Paiement>> LirePaiementsDeRegleAsync(string cleMarchand, CancellationToken annulation);

    // Applique une règle aux paiements du marchand, sauf à ceux dont l'utilisateur a choisi la catégorie (RG-CLA-03).
    Task AppliquerRegleAsync(string cleMarchand, Guid idCategorie, DateTimeOffset maintenant, CancellationToken annulation);

    // Ajoute un paiement.
    void AjouterPaiement(Paiement paiement);

    // Supprime un paiement.
    void SupprimerPaiement(Paiement paiement);

    // Choix gardés des attentes disparues d'un compte, des plus anciens aux plus récents.
    Task<IReadOnlyList<ChoixAttente>> LireChoixAttenteAsync(Guid idCompte, CancellationToken annulation);

    // Garde le choix d'une attente disparue.
    void AjouterChoixAttente(ChoixAttente choix);

    // Retire un choix gardé, reporté ou périmé.
    void SupprimerChoixAttente(ChoixAttente choix);

    // Supprime les paiements et les choix gardés des comptes donnés, et renvoie les identifiants des paiements
    // comptabilisés supprimés.
    Task<IReadOnlyList<Guid>> SupprimerPaiementsDesComptesAsync(IReadOnlyCollection<Guid> idComptes, CancellationToken annulation);

    // Une seule modification des catégories à la fois par utilisateur, attendue jusqu'à la fin de l'autre ; c'est
    // le verrou que prend aussi le déclencheur du MPD, pris ici avant toute lecture pour que les vérifications et
    // le déclencheur voient le même état, et que deux déplacements croisés ne s'interbloquent pas (RG-CAT-03).
    Task VerrouillerCategoriesAsync(CancellationToken annulation);

    // Une seule importation à la fois par compte, attendue jusqu'à la fin de l'autre.
    Task VerrouillerCompteAsync(Guid idCompte, CancellationToken annulation);

    // Verrou du classement de l'utilisateur : partagé pour classer des paiements (imports, annulation d'un
    // choix), exclusif pour changer les règles ou supprimer une catégorie ; un paiement importé pendant
    // qu'une règle change reçoit ainsi la catégorie de la règle à jour.
    Task VerrouillerClassementAsync(bool exclusif, CancellationToken annulation);

    // Règles de classement.
    Task<IReadOnlyList<RegleClassement>> LireReglesAsync(CancellationToken annulation);

    // Règle par identifiant.
    Task<RegleClassement?> LireRegleAsync(Guid idRegle, CancellationToken annulation);

    // Règle d'un marchand.
    Task<RegleClassement?> LireRegleParMarchandAsync(string cleMarchand, CancellationToken annulation);

    // Crée ou remplace la règle d'un marchand, sans doublon même si deux demandes arrivent ensemble.
    Task DefinirRegleAsync(Guid idRegle, Marchand marchand, Guid idCategorie, DateTimeOffset maintenant, CancellationToken annulation);

    // Supprime une règle.
    void SupprimerRegle(RegleClassement regle);

    // Supprime paiements, choix gardés, règles et catégories de l'utilisateur (RG-RGPD-02).
    Task SupprimerToutAsync(CancellationToken annulation);
}

// Sommes d'une catégorie (feuille) sur une période.
public sealed record SommeCategorie(Guid IdCategorie, decimal Debits, decimal Credits, int Nombre, int NombreEnAttente);

// Sommes d'un mois.
public sealed record SommeMois(int Annee, int Mois, decimal Debits, decimal Credits, int Nombre);

// Critères communs des statistiques (RG-STA-02, RG-STA-05, RG-STA-06).
public sealed record CriteresStatistiques(DateOnly Debut, DateOnly Fin, Devise Devise, IReadOnlyCollection<Guid>? Comptes);

// Critères de la liste des paiements.
public sealed record CriteresPaiements(
    DateOnly? Debut,
    DateOnly? Fin,
    IReadOnlyCollection<Guid>? Categories,
    IReadOnlyCollection<Guid>? Comptes,
    StatutPaiement? Statut,
    (DateOnly Date, Guid Id)? Apres,
    int Taille);

// Requêtes de lecture du module (sans suivi), pour le graphique et les listes.
public interface IRequetesLedger
{
    // Sommes par catégorie sur la période.
    Task<IReadOnlyList<SommeCategorie>> SommesParCategorieAsync(CriteresStatistiques criteres, CancellationToken annulation);

    // Sommes par mois des catégories données.
    Task<IReadOnlyList<SommeMois>> SommesParMoisAsync(CriteresStatistiques criteres, IReadOnlyCollection<Guid> categories, CancellationToken annulation);

    // Page de paiements, du plus récent au plus ancien.
    Task<IReadOnlyList<Paiement>> PaiementsAsync(CriteresPaiements criteres, CancellationToken annulation);

    // Tous les paiements de l'utilisateur (export).
    Task<IReadOnlyList<Paiement>> TousLesPaiementsAsync(CancellationToken annulation);

    // Tous les choix gardés de l'utilisateur (export).
    Task<IReadOnlyList<ChoixAttente>> TousLesChoixAttenteAsync(CancellationToken annulation);
}
