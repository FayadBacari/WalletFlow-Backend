using System.ComponentModel.DataAnnotations;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MimeKit;
using WalletFlow.BuildingBlocks.Infrastructure.Configuration;
using WalletFlow.Notifications.Application.Ports;

namespace WalletFlow.Notifications.Infrastructure.Emails;

// Mode d'envoi : Smtp par défaut ; Dossier seulement en développement (fichiers .eml, rien ne sort de la machine).
public enum ModeEnvoi
{
    Dossier,
    Smtp,
}

// Configuration de l'envoi (section « Emails ») ; le mot de passe SMTP vient des secrets, jamais du dépôt.
public sealed class OptionsEmails
{
    public ModeEnvoi Mode { get; set; } = ModeEnvoi.Smtp;

    [Required]
    [EmailAddress]
    public string Expediteur { get; set; } = string.Empty;

    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string NomExpediteur { get; set; } = "WalletFlow";

    // Dossier des fichiers .eml (mode Dossier).
    public string Dossier { get; set; } = ".outils/emails";

    // Serveur SMTP (mode Smtp).
    public string? Hote { get; set; }

    [Range(1, 65535)]
    public int Port { get; set; } = 587;

    public string? Utilisateur { get; set; }

    public string? MotDePasse { get; set; }

    // Délai maximal d'un envoi.
    [Range(1, 300)]
    public int DelaiSecondes { get; set; } = 30;
}

// Le mode Smtp exige un serveur ; le mot de passe va avec l'utilisateur. Le mode Dossier est refusé hors
// développement : un oubli de configuration en production écrirait les e-mails sur le disque sans les envoyer.
// Hors développement, l'expéditeur ne garde pas l'adresse d'exemple.
public sealed class ValidationOptionsEmails(IHostEnvironment environnement) : IValidateOptions<OptionsEmails>
{
    // Règles croisées des options.
    public ValidateOptionsResult Validate(string? name, OptionsEmails options)
    {
        if (options.Mode == ModeEnvoi.Dossier && !environnement.IsDevelopment())
        {
            return ValidateOptionsResult.Fail("Emails:Mode Dossier est réservé au développement : configurer le serveur SMTP.");
        }

        if (options.Mode == ModeEnvoi.Smtp && string.IsNullOrWhiteSpace(options.Hote))
        {
            return ValidateOptionsResult.Fail("Emails:Hote est requis en mode Smtp.");
        }

        if (ConfigurationExigee.Exigee(environnement) && ConfigurationExigee.Factice(options.Expediteur))
        {
            return ValidateOptionsResult.Fail("Emails:Expediteur garde une adresse d'exemple (.invalid) : configurez la vraie valeur.");
        }

        return string.IsNullOrEmpty(options.Utilisateur) == string.IsNullOrEmpty(options.MotDePasse)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Emails:Utilisateur et Emails:MotDePasse vont ensemble.");
    }
}

// Message MIME en texte brut, commun aux deux modes.
internal static class MessagesMime
{
    // Construit le message ; MimeKit encode les en-têtes, ce qui empêche toute injection par le sujet.
    public static MimeMessage Creer(OptionsEmails options, EmailSortant email)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(options.NomExpediteur, options.Expediteur));
        if (!MailboxAddress.TryParse(email.Destinataire, out var destinataire))
        {
            throw new AdresseEmailInvalideException();
        }

        message.To.Add(destinataire);
        message.Subject = email.Sujet;
        message.Body = new TextPart("plain") { Text = email.Corps };
        return message;
    }
}

// Envoi par SMTP avec STARTTLS obligatoire (ou TLS dès la connexion sur le port 465).
public sealed class EnvoiSmtp(IOptions<OptionsEmails> options) : IEnvoiEmails
{
    // Ouvre une connexion, envoie, ferme.
    public async Task EnvoyerAsync(EmailSortant email, CancellationToken annulation)
    {
        var o = options.Value;
        using var delai = CancellationTokenSource.CreateLinkedTokenSource(annulation);
        delai.CancelAfter(TimeSpan.FromSeconds(o.DelaiSecondes));
        using var client = new SmtpClient { Timeout = o.DelaiSecondes * 1000 };
        await client.ConnectAsync(o.Hote!, o.Port, o.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls, delai.Token);
        if (!string.IsNullOrEmpty(o.Utilisateur))
        {
            await client.AuthenticateAsync(o.Utilisateur, o.MotDePasse!, delai.Token);
        }

        using var message = MessagesMime.Creer(o, email);
        await client.SendAsync(new SendRequest(message), delai.Token);
        await client.DisconnectAsync(quit: true, delai.Token);
    }
}

// Développement : chaque e-mail devient un fichier .eml dans le dossier configuré, relatif à la racine du site.
public sealed class EnvoiDossier(IOptions<OptionsEmails> options, IHostEnvironment environnement, TimeProvider horloge) : IEnvoiEmails
{
    // Écrit le message dans un nouveau fichier.
    public async Task EnvoyerAsync(EmailSortant email, CancellationToken annulation)
    {
        var o = options.Value;
        var dossier = Path.GetFullPath(o.Dossier, environnement.ContentRootPath);
        Directory.CreateDirectory(dossier);
        var chemin = Path.Combine(dossier, $"{horloge.GetUtcNow():yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.eml");
        using var message = MessagesMime.Creer(o, email);
        await message.WriteToAsync(chemin, annulation);
    }
}
