using WalletFlow.Application.Configuration;
using WalletFlow.Application.Emails;

namespace WalletFlow.Application.UserAccounts;

// Envoie les e-mails de l'inscription pendant la requête (GR Auth, SS §2) : le lien de confirmation, ou l'avis au propriétaire
// d'une adresse déjà confirmée. Le lien pointe vers la page du site qui demande le mot de passe avant de confirmer (SS §9).
public class RegistrationEmailSending
{
    // La page du site où le lien de confirmation mène.
    public const string ConfirmationPagePath = "/confirm-email";

    private readonly IEmailSender emailSender;
    private readonly IAccountRegistrationEmails registrationEmails;
    private readonly PublicWebsiteSettings websiteSettings;

    // Reçoit l'envoi des e-mails, leurs textes et l'adresse du site.
    public RegistrationEmailSending(IEmailSender emailSender, IAccountRegistrationEmails registrationEmails, PublicWebsiteSettings websiteSettings)
    {
        this.emailSender = emailSender;
        this.registrationEmails = registrationEmails;
        this.websiteSettings = websiteSettings;
    }

    // Envoie le lien de confirmation, avec ce jeton. Renvoie faux si l'e-mail n'a pas pu partir.
    public async Task<bool> TrySendConfirmationAsync(string email, string linkToken, CancellationToken cancellationToken = default)
    {
        var confirmationEmail = registrationEmails.CreateConfirmationEmail(email, websiteSettings.BuildLink(ConfirmationPagePath, linkToken));

        return await TrySendAsync(confirmationEmail, cancellationToken);
    }

    // Prévient le propriétaire d'une adresse déjà confirmée qu'une inscription l'a utilisée. Renvoie faux si l'e-mail n'a pas pu
    // partir.
    public async Task<bool> TrySendAddressAlreadyUsedAsync(string email, CancellationToken cancellationToken = default)
    {
        return await TrySendAsync(registrationEmails.CreateAddressAlreadyUsedEmail(email), cancellationToken);
    }

    // Envoie un e-mail, et dit s'il est parti.
    private async Task<bool> TrySendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        try
        {
            await emailSender.SendAsync(message, cancellationToken);
            return true;
        }
        catch (EmailCouldNotBeSentException)
        {
            return false;
        }
    }
}
