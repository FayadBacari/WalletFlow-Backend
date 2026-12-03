namespace WalletFlow.Domain.UsersAndSecurity;

// Le profil WalletFlow d'une personne inscrite chez Keycloak : un utilisateur ou un administrateur.
// Correspond à la table utilisateur du MPD (DD §3). Les dates sont en UTC.
// Chaque valeur se donne à la création (« init »). Ensuite, seules les règles écrites dans cette classe
// changent l'état du compte : aucun autre code ne peut le mettre dans un état interdit.
public class User
{
    private string email = string.Empty;
    private string? lastName = null;
    private string? firstName = null;
    private DateTime? deletionRequestedAt = null;
    private DateOnly? lastSuggestionMonth = null;
    private NotificationChannel notificationChannel = NotificationChannel.Email;
    private string? termsVersion = null;
    private DateTime? termsAcceptedAt = null;
    private Guid keycloakSubject = Guid.Empty;
    private DateTime? lastBackupCodeAlertAt = null;

    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée un compte par le constructeur public, qui vérifie chaque règle.
    internal User()
    {
    }

    // Crée le profil d'un compte Keycloak (GR Auth) : son identifiant chez Keycloak, son adresse, que Keycloak a déjà confirmée,
    // et l'acceptation des CGU qu'il vient de donner. Il n'a pas de mot de passe dans l'API : Keycloak le garde.
    public User(Guid keycloakSubject, string email, TermsAcceptance termsAcceptance)
    {
        if (keycloakSubject == Guid.Empty)
        {
            throw new ArgumentException("L'identifiant Keycloak est vide.", nameof(keycloakSubject));
        }

        if (!EmailAddressRules.IsValid(email) || email != EmailAddressRules.Normalize(email))
        {
            throw new ArgumentException("L'adresse e-mail n'est pas valable, ou n'est pas sous sa forme enregistrée.", nameof(email));
        }

        this.keycloakSubject = keycloakSubject;
        this.email = email;
        AcceptTerms(termsAcceptance);
    }

    // id_utilisateur
    public Guid Id { get; internal init; } = Guid.NewGuid();

    // email_utilisateur : copie de l'adresse que Keycloak a confirmée (D9), toujours en minuscules. Elle sert aux e-mails de l'API.
    public string Email
    {
        get => email;
        internal init => email = value;
    }

    // nom_utilisateur : facultatif.
    public string? LastName
    {
        get => lastName;
        internal init => lastName = value;
    }

    // prenom_utilisateur : facultatif.
    public string? FirstName
    {
        get => firstName;
        internal init => firstName = value;
    }

    // role_utilisateur : utilisateur par défaut, administrateur seulement depuis le serveur.
    public UserRole Role { get; internal init; } = UserRole.User;

    // canal_notification : e-mail par défaut.
    public NotificationChannel NotificationChannel
    {
        get => notificationChannel;
        internal init => notificationChannel = value;
    }

    // date_demande_suppression : vide s'il n'y a pas de demande de suppression.
    public DateTime? DeletionRequestedAt
    {
        get => deletionRequestedAt;
        internal init => deletionRequestedAt = value;
    }

    // dernier_mois_suggestions : premier jour du dernier mois dont les suggestions ont été calculées, vide avant le premier calcul.
    public DateOnly? LastSuggestionMonth
    {
        get => lastSuggestionMonth;
        internal init => lastSuggestionMonth = value;
    }

    // version_cgu_acceptee : la version des CGU acceptée à l'inscription, vide pour un compte créé avant leur enregistrement.
    public string? TermsVersion
    {
        get => termsVersion;
        internal init => termsVersion = value;
    }

    // date_acceptation_cgu : la date de cette acceptation, vide avec la version.
    public DateTime? TermsAcceptedAt
    {
        get => termsAcceptedAt;
        internal init => termsAcceptedAt = value;
    }

    // sujet_keycloak : l'identifiant du compte chez Keycloak, qui garde l'identité, le mot de passe et la double authentification.
    // Il ne change jamais.
    public Guid KeycloakSubject
    {
        get => keycloakSubject;
        internal init => keycloakSubject = value;
    }

    // date_alerte_code_secours : la connexion par code de secours la plus récente déjà signalée, vide si aucune ne l'a été.
    public DateTime? LastBackupCodeAlertAt
    {
        get => lastBackupCodeAlertAt;
        internal init => lastBackupCodeAlertAt = value;
    }

    // Garde l'acceptation des CGU que la personne vient de donner, à la création de son profil (GR Auth).
    public void AcceptTerms(TermsAcceptance acceptance)
    {
        termsVersion = acceptance.Version;
        termsAcceptedAt = acceptance.AcceptedAt;
    }

    // Note que les stratégies de ce mois sont calculées : elles ne le seront plus (GR Stratégies). Le mois est un premier jour de mois,
    // après le dernier mois noté : un autre jour, ou un retour en arrière, est refusé.
    public void NoteSuggestionMonth(DateOnly month)
    {
        if (month.Day != 1 || (lastSuggestionMonth is DateOnly noted && month <= noted))
        {
            throw new ArgumentException("Le mois n'est pas un premier jour de mois, ou il n'est pas après le dernier mois noté.", nameof(month));
        }

        lastSuggestionMonth = month;
    }

    // Garde le canal choisi pour recevoir les alertes (GR Notif). Tant que l'application mobile n'existe pas, toutes les alertes
    // partent quand même par e-mail : le choix du téléphone est gardé pour plus tard. Une valeur hors de la liste est refusée.
    public void ChangeNotificationChannel(NotificationChannel newChannel)
    {
        if (!Enum.IsDefined(newChannel))
        {
            throw new ArgumentOutOfRangeException(nameof(newChannel), "Ce canal n'est pas dans la liste.");
        }

        notificationChannel = newChannel;
    }

    // Remplace le nom et le prénom (GR Compte). Un nom vide (null) est effacé.
    // Ils arrivent déjà sous leur forme enregistrée : une autre forme, ou un nom qui ne respecte pas les règles, est refusé
    // (voir PersonalNameRules). Un texte fait seulement d'espaces, par exemple, aurait dû devenir null.
    public void ReplaceName(string? newLastName, string? newFirstName)
    {
        if (!IsValidSavedName(newLastName) || !IsValidSavedName(newFirstName))
        {
            throw new ArgumentException("Le nom ou le prénom n'a pas sa forme enregistrée, ou ne respecte pas les règles du dictionnaire de données.");
        }

        lastName = newLastName;
        firstName = newFirstName;
    }

    // Renvoie vrai si le nom est déjà sous sa forme enregistrée et respecte les règles.
    private static bool IsValidSavedName(string? name)
    {
        return name == PersonalNameRules.Normalize(name)
            && PersonalNameRules.IsValid(name);
    }

    // Remplace l'adresse de connexion par la nouvelle adresse, une fois confirmée (GR Compte).
    // Elle arrive déjà sous sa forme enregistrée, en minuscules : une autre forme est refusée (voir EmailAddressRules).
    public void ReplaceEmail(string newEmail)
    {
        if (newEmail != EmailAddressRules.Normalize(newEmail) || !EmailAddressRules.IsValid(newEmail))
        {
            throw new ArgumentException("La nouvelle adresse e-mail n'a pas le format enregistré en base.", nameof(newEmail));
        }

        email = newEmail;
    }

    // Demande la suppression du compte à cette date : il sera effacé 30 jours après, sauf si l'utilisateur se reconnecte
    // avant (GR Suppression). Une demande déjà en cours ne repart pas à zéro.
    public void RequestDeletion(DateTime now)
    {
        if (deletionRequestedAt != null)
        {
            throw new InvalidOperationException("La suppression de ce compte est déjà demandée.");
        }

        deletionRequestedAt = now;
    }

    // Annule la demande de suppression : une connexion réussie pendant les 30 jours rouvre le compte (GR Suppression).
    public void CancelDeletion()
    {
        deletionRequestedAt = null;
    }

    // Note qu'une connexion par code de secours faite à cette date est signalée. Renvoie faux, sans rien changer, si une connexion
    // aussi récente l'a déjà été : chaque connexion n'envoie qu'une alerte (GR Notifications).
    public bool RecordBackupCodeAlert(DateTime loginAt)
    {
        if (lastBackupCodeAlertAt >= loginAt)
        {
            return false;
        }

        lastBackupCodeAlertAt = loginAt;
        return true;
    }

    // Renvoie vrai si la suppression du compte est demandée depuis 30 jours ou plus : il peut être effacé.
    public bool IsDueForErasureAt(DateTime now)
    {
        return deletionRequestedAt != null && AccountDeletionRules.FindErasureMoment(deletionRequestedAt.Value) <= now;
    }
}
