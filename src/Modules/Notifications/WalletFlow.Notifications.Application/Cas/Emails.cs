using System.Globalization;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Domain;
using WalletFlow.Users.Contracts;

namespace WalletFlow.Notifications.Application.Cas;

// E-mail d'une alerte (RG-ALE-08), relu au moment de l'envoi : rien ne part si l'utilisateur a désactivé les
// e-mails, si son compte est en cours de suppression, ou si l'alerte a été lue ou supprimée entre-temps.
public sealed class EnvoyerEmailAlerte(IDepotNotifications depot, IUniteDeTravailNotifications unite, ILecteurContacts contacts, IEnvoiEmails envoi)
{
    // Envoie l'e-mail de l'alerte.
    public async Task ExecuterAsync(Guid idAlerte, CancellationToken annulation)
    {
        var contact = await contacts.LireAsync(annulation);
        if (contact is not { AlertesEmail: true })
        {
            return;
        }

        var alerte = await depot.LireAsync(idAlerte, annulation);

        // La transaction de lecture se termine avant l'envoi, qui peut prendre plusieurs secondes.
        await unite.ValiderAsync(annulation);
        if (alerte is null || alerte.LueLe is not null)
        {
            return;
        }

        await envoi.EnvoyerAsync(GabaritsEmails.Alerte(contact.Email, alerte), annulation);
    }
}

// Avertissement de suppression pour inactivité (RG-RGPD-04), envoyé même si les alertes par e-mail sont
// désactivées : il ne s'agit pas d'une alerte.
public sealed class EnvoyerEmailInactivite(ILecteurContacts contacts, IEnvoiEmails envoi)
{
    // Envoie l'avertissement.
    public async Task ExecuterAsync(InactiviteSignalee e, CancellationToken annulation)
    {
        if (await contacts.LireAsync(annulation) is { } contact)
        {
            await envoi.EnvoyerAsync(GabaritsEmails.Inactivite(contact.Email, e.SuppressionLe), annulation);
        }
    }
}

// Textes des e-mails : le type d'alerte et le nom du sujet, jamais de montant, de libellé ni de lien de
// connexion automatique (§10 de la stratégie de sécurité).
public static class GabaritsEmails
{
    private const string Pied = "\n\nCet e-mail vous est envoyé parce que les alertes par e-mail sont activées. Vous pouvez les désactiver dans les réglages de l'application.\n";

    private static readonly CultureInfo Francais = CultureInfo.GetCultureInfo("fr-FR");

    // E-mail d'une alerte.
    public static EmailSortant Alerte(string destinataire, Alerte alerte)
    {
        var (sujet, phrase) = alerte.Type switch
        {
            TypeAlerte.Doublon => ("Prélèvement en double", $"un prélèvement en double sur votre abonnement « {alerte.NomSujet} »"),
            TypeAlerte.HaussePrix => ("Hausse de prix", $"une hausse de prix de votre abonnement « {alerte.NomSujet} »"),
            TypeAlerte.ConsentementBientotExpire => ("Accès à votre banque bientôt expiré", $"que l'accès à votre banque « {alerte.NomSujet} » expire {Echeance(alerte.DateEvenement)}"),
            TypeAlerte.ConsentementExpire => ("Accès à votre banque expiré", $"que l'accès à votre banque « {alerte.NomSujet} » a expiré"),
            _ => ("Votre banque ne répond plus", $"que votre banque « {alerte.NomSujet} » ne répond plus depuis plusieurs jours"),
        };
        return new EmailSortant(
            destinataire,
            $"WalletFlow : {sujet}",
            $"Bonjour,\n\nWalletFlow a relevé {phrase}. Ouvrez l'application pour voir le détail." + Pied);
    }

    // Date d'expiration écrite en toutes lettres : l'alerte peut partir à moins de 7 jours de l'échéance
    // (connexion récente, vérification manquée), un délai relatif serait faux.
    private static string Echeance(DateOnly? date) => date is { } jour ? "le " + jour.ToString("d MMMM yyyy", Francais) : "bientôt";

    // Avertissement d'inactivité.
    public static EmailSortant Inactivite(string destinataire, DateOnly suppressionLe) => new(
        destinataire,
        "WalletFlow : votre compte va être supprimé",
        "Bonjour,\n\nVotre compte WalletFlow n'a pas été utilisé depuis près de deux ans. Il sera supprimé avec toutes ses données le "
            + suppressionLe.ToString("d MMMM yyyy", Francais)
            + ". Pour le garder, ouvrez l'application et connectez-vous avant cette date.\n");
}
