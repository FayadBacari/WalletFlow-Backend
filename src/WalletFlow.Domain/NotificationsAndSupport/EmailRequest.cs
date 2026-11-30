using System.Net;

namespace WalletFlow.Domain.NotificationsAndSupport;

// Un e-mail qui attend dans la file. La file est gardée en base : un redémarrage du serveur ne perd aucune demande (SS §9).
// Correspond à la table demande_email du MPD (DD §9.4). Les dates sont en UTC.
// Une demande ne contient aucun secret : le lien d'un e-mail n'est créé qu'au moment de l'envoi.
// Chaque sorte de demande se crée par sa propre méthode, avec exactement ce dont elle a besoin. Ensuite, elle ne peut
// que noter ses essais ratés, jusqu'au dernier.
public class EmailRequest
{
    private short failedTryCount = 0;
    private DateTime nextTryAt;

    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée une demande par ses méthodes de création, qui vérifient chaque règle.
    internal EmailRequest()
    {
    }

    // id_demande_email
    public Guid Id { get; internal init; } = Guid.NewGuid();

    // type_demande_email
    public EmailRequestType Type { get; internal init; }

    // adresse_email_demande : seulement quand l'e-mail ne part pas à l'adresse du compte : l'adresse saisie pour une
    // récupération, la nouvelle adresse à confirmer, l'ancienne adresse prévenue, ou l'adresse du compte effacé.
    public string? EmailAddress { get; internal init; }

    // adresse_ip_demande : seulement pour une récupération, celle de la requête qui l'a demandée : son résultat va au journal
    // de sécurité avec elle quand la demande sort de la file. Aucune autre demande ne garde d'adresse IP (DD §9.4) : ce qui
    // l'a demandée est déjà noté au journal, avec son adresse IP.
    public IPAddress? IpAddress { get; internal init; }

    // date_demande_email : donnée par l'horloge de l'application. C'est aussi la date du premier essai.
    public DateTime RequestedAt { get; internal init; }

    // nb_essais_envoi : les essais déjà ratés.
    public short FailedTryCount
    {
        get => failedTryCount;
        internal init => failedTryCount = value;
    }

    // date_prochain_essai
    public DateTime NextTryAt
    {
        get => nextTryAt;
        internal init => nextTryAt = value;
    }

    // id_utilisateur : vide pour une récupération, qui entre dans la file avant de savoir si l'adresse a un compte,
    // et pour une réponse au support, qui lit son adresse dans sa demande.
    public Guid? UserId { get; internal init; }

    // id_alerte : seulement pour un e-mail d'alerte, lié à l'alerte qu'il annonce.
    public Guid? AlertId { get; internal init; }

    // id_reponse : seulement pour une réponse au support, liée à la réponse qu'elle envoie.
    public Guid? SupportResponseId { get; internal init; }

    // Le visiteur demande à retrouver son mot de passe, avec cette adresse, déjà vérifiée et en minuscules (GR Auth).
    public static EmailRequest ForPasswordRecovery(string emailAddress, IPAddress? ipAddress, DateTime now)
    {
        return Create(EmailRequestType.PasswordRecovery, null, emailAddress, ipAddress, now);
    }

    // Un visiteur vient d'inscrire ce compte, neuf ou pas encore confirmé : il recevra le lien qui confirme son adresse, créé
    // au moment de l'envoi (GR Auth).
    public static EmailRequest ForSignupConfirmationLink(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.SignupConfirmationLink, userId, null, null, now);
    }

    // Un visiteur vient de s'inscrire avec l'adresse de ce compte, déjà confirmée : son propriétaire est prévenu, et le compte
    // ne change pas (SS §2).
    public static EmailRequest ForSignupAttemptNotice(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.SignupAttemptNotice, userId, null, null, now);
    }

    // Un essai de connexion vient de bloquer le compte : son propriétaire reçoit un lien de déblocage (GR Auth).
    public static EmailRequest ForAccountUnlock(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.AccountUnlock, userId, null, null, now);
    }

    // L'utilisateur demande cette nouvelle adresse, déjà vérifiée et en minuscules (GR Compte).
    public static EmailRequest ForEmailChange(Guid userId, string newEmailAddress, DateTime now)
    {
        return Create(EmailRequestType.EmailChange, userId, newEmailAddress, null, now);
    }

    // La nouvelle adresse vient d'être confirmée : l'adresse que le compte quitte est prévenue (GR Compte).
    public static EmailRequest ForEmailChangedNotice(Guid userId, string oldEmailAddress, DateTime now)
    {
        return Create(EmailRequestType.EmailChangedNotice, userId, oldEmailAddress, null, now);
    }

    // Le compte vient de se connecter depuis un appareil qu'il ne connaissait pas (GR Notif).
    public static EmailRequest ForNewDevice(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.NewDevice, userId, null, null, now);
    }

    // Le mot de passe du compte vient de changer (GR Notif).
    public static EmailRequest ForPasswordChange(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.PasswordChange, userId, null, null, now);
    }

    // La double authentification du compte vient d'être désactivée (GR Notif).
    public static EmailRequest ForTwoFactorDeactivation(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.TwoFactorDeactivation, userId, null, null, now);
    }

    // Un code de secours du compte vient de servir (GR Notif).
    public static EmailRequest ForBackupCodeUse(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.BackupCodeUse, userId, null, null, now);
    }

    // L'utilisateur vient de demander la suppression de son compte (GR Suppression).
    public static EmailRequest ForDeletionRequest(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.DeletionRequest, userId, null, null, now);
    }

    // Une connexion vient d'annuler la suppression du compte (GR Suppression).
    public static EmailRequest ForDeletionCancellation(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.DeletionCancellation, userId, null, null, now);
    }

    // Le compte vient d'être effacé, dans la même transaction : la demande ne vise plus de compte, et garde son adresse, en
    // minuscules comme celle du compte, jusqu'à l'envoi (DD §9.4). Elle n'a pas d'adresse IP, comme toute demande qui n'est pas une
    // récupération.
    public static EmailRequest ForAccountErasure(string erasedAccountEmail, DateTime now)
    {
        return Create(EmailRequestType.AccountErasure, null, erasedAccountEmail, null, now);
    }

    // L'administrateur fait envoyer au compte le lien qui désactive sa double authentification (GR Admin).
    public static EmailRequest ForTwoFactorDeactivationLink(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.TwoFactorDeactivationLink, userId, null, null, now);
    }

    // L'administrateur vient d'écrire cette réponse. Elle ne vise aucun compte, et ne garde aucune adresse : elle part à
    // l'adresse lue dans sa demande au moment de l'envoi, celle du compte ou celle du visiteur (DD §9.4).
    public static EmailRequest ForSupportResponse(SupportResponse response)
    {
        return new EmailRequest
        {
            Type = EmailRequestType.SupportResponse,
            SupportResponseId = response.Id,
            RequestedAt = response.SentAt,
            NextTryAt = response.SentAt
        };
    }

    // Une alerte vient d'être créée pour l'utilisateur (DD §9.3). Elle n'a pas d'adresse IP.
    public static EmailRequest ForAlert(Alert alert)
    {
        return new EmailRequest
        {
            Type = EmailRequestType.Alert,
            UserId = alert.UserId,
            AlertId = alert.Id,
            RequestedAt = alert.CreatedAt,
            NextTryAt = alert.CreatedAt
        };
    }

    // Note un essai raté. Renvoie vrai si un autre essai est prévu, à sa date ; faux si c'était le dernier :
    // la demande est alors abandonnée (SS §9).
    public bool RecordFailedTry(DateTime now)
    {
        if (failedTryCount >= EmailRequestRules.MaximumTries)
        {
            throw new InvalidOperationException("Cette demande a déjà fait tous ses essais.");
        }

        failedTryCount = (short)(failedTryCount + 1);

        if (failedTryCount == EmailRequestRules.MaximumTries)
        {
            return false;
        }

        nextTryAt = now + EmailRequestRules.FindWaitAfterFailures(failedTryCount);
        return true;
    }

    // Crée une demande dont le premier essai part tout de suite.
    private static EmailRequest Create(
        EmailRequestType type,
        Guid? userId,
        string? emailAddress,
        IPAddress? ipAddress,
        DateTime now)
    {
        return new EmailRequest
        {
            Type = type,
            UserId = userId,
            EmailAddress = emailAddress,
            IpAddress = ipAddress,
            RequestedAt = now,
            NextTryAt = now
        };
    }
}
