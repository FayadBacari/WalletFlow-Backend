using WalletFlow.Banking.Contracts;
using WalletFlow.BuildingBlocks.Infrastructure.Messagerie;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.Notifications.Application;
using WalletFlow.Notifications.Application.Cas;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Infrastructure.Emails;
using WalletFlow.Subscriptions.Contracts;
using WalletFlow.Users.Contracts;
using Wolverine.ErrorHandling;
using Wolverine.Runtime.Handlers;

namespace WalletFlow.Notifications.Infrastructure.Messagerie;

// Événements des autres modules transformés en alertes, au nom de leur utilisateur.
public static class GestionnaireAlertes
{
    // Prélèvement en double.
    public static Task Handle(DoublonDetecte e, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<EnregistrerAlertes>(e.IdUtilisateur, cas => cas.ExecuterAsync(e, annulation));

    // Hausse de prix.
    public static Task Handle(HausseDePrixDetectee e, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<EnregistrerAlertes>(e.IdUtilisateur, cas => cas.ExecuterAsync(e, annulation));

    // Consentement bientôt expiré.
    public static Task Handle(ConsentementBientotExpire e, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<EnregistrerAlertes>(e.IdUtilisateur, cas => cas.ExecuterAsync(e, annulation));

    // Consentement expiré.
    public static Task Handle(ConsentementExpire e, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<EnregistrerAlertes>(e.IdUtilisateur, cas => cas.ExecuterAsync(e, annulation));

    // Connexion en erreur.
    public static Task Handle(ConnexionEnErreur e, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<EnregistrerAlertes>(e.IdUtilisateur, cas => cas.ExecuterAsync(e, annulation));

    // Abonnements supprimés : leurs alertes partent.
    public static Task Handle(AbonnementsSupprimes e, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<OublierAlertes>(e.IdUtilisateur, cas => cas.ExecuterAsync(e, annulation));

    // Connexion supprimée : ses alertes partent.
    public static Task Handle(ConnexionSupprimee e, ExecuteurUtilisateur executeur, CancellationToken annulation) =>
        executeur.ExecuterAsync<OublierAlertes>(e.IdUtilisateur, cas => cas.ExecuterAsync(e, annulation));
}

// E-mails, repris avec des délais croissants : un serveur d'envoi indisponible n'empêche jamais l'alerte
// d'exister dans l'application (§10). Une adresse illisible ne se répare pas en attendant : l'e-mail est
// abandonné et journalisé, au lieu de finir dans la file d'erreur après des heures de reprises.
public static class GestionnaireEmails
{
    // Reprises : d'abord rapprochées, puis espacées sur plusieurs heures.
    public static void Configure(HandlerChain chaine) =>
        chaine.OnAnyException()
            .RetryWithCooldown(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1))
            .Then.ScheduleRetry(TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6));

    // E-mail d'une alerte.
    public static async Task Handle(EmailAlerteDemande message, ExecuteurUtilisateur executeur, JournalEmails journal, CancellationToken annulation)
    {
        try
        {
            await executeur.ExecuterAsync<EnvoyerEmailAlerte>(message.IdUtilisateur, cas => cas.ExecuterAsync(message.IdAlerte, annulation));
        }
        catch (AdresseEmailInvalideException)
        {
            journal.AdresseIllisible("d'alerte", message.IdUtilisateur);
        }
    }

    // Avertissement d'inactivité (RG-RGPD-04).
    public static async Task Handle(InactiviteSignalee message, ExecuteurUtilisateur executeur, JournalEmails journal, CancellationToken annulation)
    {
        try
        {
            await executeur.ExecuterAsync<EnvoyerEmailInactivite>(message.IdUtilisateur, cas => cas.ExecuterAsync(message, annulation));
        }
        catch (AdresseEmailInvalideException)
        {
            journal.AdresseIllisible("d'inactivité", message.IdUtilisateur);
        }
    }
}

// Purge quotidienne des alertes anciennes (RG-ALE-07).
public static class GestionnairePurge
{
    // Supprime les alertes de plus de 12 mois.
    public static Task Handle(PurgeAlertesDemandee message, PurgerAlertes purge, CancellationToken annulation) =>
        purge.ExecuterAsync(annulation);
}

// Tâche quotidienne de purge des alertes, à 3 h 30, heure de Paris.
public sealed class TachePurgeAlertes(PublicationPlanifiee publication, TimeProvider horloge) : ITachePlanifiee
{
    public string Nom => "notifications.purge_alertes";

    // Prochaine exécution.
    public DateTimeOffset ProchaineExecution(DateTimeOffset maintenant) =>
        Calendrier.ProchaineHeureParis(maintenant, new TimeOnly(3, 30));

    // Dépose le message de purge.
    public async Task ExecuterAsync(CancellationToken annulation) =>
        await publication.PublierAsync(new PurgeAlertesDemandee(horloge.GetUtcNow()));
}
