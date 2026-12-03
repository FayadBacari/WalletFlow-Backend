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

    // adresse_email_demande : seulement quand l'e-mail ne part pas à l'adresse du compte : l'ancienne adresse prévenue, ou
    // l'adresse du compte effacé.
    public string? EmailAddress { get; internal init; }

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

    // id_utilisateur : vide pour l'effacement d'un compte, qui n'existe plus, et pour une réponse au support, qui lit son adresse
    // dans sa demande.
    public Guid? UserId { get; internal init; }

    // id_alerte : seulement pour un e-mail d'alerte, lié à l'alerte qu'il annonce.
    public Guid? AlertId { get; internal init; }

    // id_reponse : seulement pour une réponse au support, liée à la réponse qu'elle envoie.
    public Guid? SupportResponseId { get; internal init; }

    // La nouvelle adresse vient d'être confirmée : l'adresse que le compte quitte est prévenue (GR Compte).
    public static EmailRequest ForEmailChangedNotice(Guid userId, string oldEmailAddress, DateTime now)
    {
        return Create(EmailRequestType.EmailChangedNotice, userId, oldEmailAddress, now);
    }

    // Le compte vient de se connecter depuis un appareil qu'il ne connaissait pas (GR Notif).
    public static EmailRequest ForNewDevice(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.NewDevice, userId, null, now);
    }

    // La double authentification du compte vient d'être désactivée (GR Notif).
    public static EmailRequest ForTwoFactorDeactivation(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.TwoFactorDeactivation, userId, null, now);
    }

    // Un code de secours du compte a servi à ce moment (GR Notif) : la demande en garde la date, que l'e-mail donne. Une connexion
    // par Keycloak se lit dans ses événements, parfois des jours plus tard après un arrêt de l'API.
    public static EmailRequest ForBackupCodeUse(Guid userId, DateTime usedAt)
    {
        return Create(EmailRequestType.BackupCodeUse, userId, null, usedAt);
    }

    // L'utilisateur vient de demander la suppression de son compte (GR Suppression).
    public static EmailRequest ForDeletionRequest(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.DeletionRequest, userId, null, now);
    }

    // Une connexion vient d'annuler la suppression du compte (GR Suppression).
    public static EmailRequest ForDeletionCancellation(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.DeletionCancellation, userId, null, now);
    }

    // Le compte vient d'être effacé, dans la même transaction : la demande ne vise plus de compte, et garde son adresse, en
    // minuscules comme celle du compte, jusqu'à l'envoi (DD §9.4).
    public static EmailRequest ForAccountErasure(string erasedAccountEmail, DateTime now)
    {
        return Create(EmailRequestType.AccountErasure, null, erasedAccountEmail, now);
    }

    // L'administrateur fait envoyer au compte le lien qui désactive sa double authentification (GR Admin).
    public static EmailRequest ForTwoFactorDeactivationLink(Guid userId, DateTime now)
    {
        return Create(EmailRequestType.TwoFactorDeactivationLink, userId, null, now);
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

    // Une alerte vient d'être créée pour l'utilisateur (DD §9.3).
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
        DateTime now)
    {
        return new EmailRequest
        {
            Type = type,
            UserId = userId,
            EmailAddress = emailAddress,
            RequestedAt = now,
            NextTryAt = now
        };
    }
}
