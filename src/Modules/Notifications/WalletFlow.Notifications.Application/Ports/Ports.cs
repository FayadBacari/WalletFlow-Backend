using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Notifications.Domain;

namespace WalletFlow.Notifications.Application.Ports;

// Transaction du module Notifications.
public interface IUniteDeTravailNotifications : IUniteDeTravail;

// Alertes de l'utilisateur courant.
public interface IDepotNotifications
{
    // Un seul traitement des alertes de l'utilisateur à la fois, attendu jusqu'à la fin de l'autre.
    Task VerrouillerAsync(CancellationToken annulation);

    // Ajoute l'alerte si son événement n'a pas déjà produit d'alerte (RG-ALE-06) ; vrai si elle est ajoutée.
    Task<bool> AjouterSiNouvelleAsync(Alerte alerte, CancellationToken annulation);

    // Une alerte.
    Task<Alerte?> LireAsync(Guid idAlerte, CancellationToken annulation);

    // Supprime une alerte.
    void Supprimer(Alerte alerte);

    // Supprime les alertes des abonnements donnés.
    Task SupprimerParAbonnementsAsync(IReadOnlyCollection<Guid> idAbonnements, CancellationToken annulation);

    // Supprime les alertes d'une connexion.
    Task SupprimerParConnexionAsync(Guid idConnexion, CancellationToken annulation);

    // Supprime toutes les alertes de l'utilisateur (RG-RGPD-02).
    Task SupprimerToutAsync(CancellationToken annulation);
}

// Lectures des alertes de l'utilisateur courant.
public interface IRequetesNotifications
{
    // Page d'alertes, des plus récentes aux plus anciennes, et nombre d'alertes non lues.
    Task<(IReadOnlyList<Alerte> Alertes, int NonLues)> ListerAsync(bool nonLuesSeulement, (DateTimeOffset CreeLe, Guid Id)? apres, int taille, CancellationToken annulation);

    // Toutes les alertes, pour l'export.
    Task<IReadOnlyList<Alerte>> ToutesAsync(CancellationToken annulation);
}

// Purge des alertes anciennes de tous les utilisateurs (RG-ALE-07).
public interface IPurgeAlertes
{
    // Supprime les alertes créées avant la date donnée ; renvoie leur nombre.
    Task<int> PurgerAsync(DateTimeOffset avant, CancellationToken annulation);
}

// E-mail à envoyer, en texte brut.
public sealed record EmailSortant(string Destinataire, string Sujet, string Corps);

// Envoi des e-mails.
public interface IEnvoiEmails
{
    // Envoie l'e-mail. Lève AdresseEmailInvalideException si l'adresse est illisible : l'e-mail est abandonné.
    // Toute autre exception signale un échec d'envoi, et l'e-mail est repris.
    Task EnvoyerAsync(EmailSortant email, CancellationToken annulation);
}

// Adresse de destinataire qu'aucune reprise ne rendra lisible. Le message ne contient jamais l'adresse.
public sealed class AdresseEmailInvalideException : Exception
{
    // Exception sans détail.
    public AdresseEmailInvalideException()
        : base("Adresse de destinataire illisible.")
    {
    }

    // Exception avec un message.
    public AdresseEmailInvalideException(string message)
        : base(message)
    {
    }

    // Exception avec un message et sa cause.
    public AdresseEmailInvalideException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
