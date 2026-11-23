namespace WalletFlow.Domain.UsersAndSecurity;

// Lien à usage unique envoyé par e-mail : seule l'empreinte du jeton est stockée.
// Correspond à la table jeton du MPD (DD §4.2). Les dates sont en UTC.
// Chaque valeur se donne à la création. Ensuite, le lien ne peut que servir, une seule fois.
public class EmailToken
{
    private DateTime? usedAt = null;
    private short passwordTryCount = 0;

    // Constructeur réservé au chargement par EF Core et aux tests : les valeurs « init » de cette classe sont internes au
    // Domain. Le code de l'application crée un lien par le constructeur public, qui vérifie chaque règle.
    internal EmailToken()
    {
    }

    // Crée un lien de ce type pour ce compte, valable jusqu'à cette date. Seul un changement d'adresse porte la nouvelle adresse,
    // sous sa forme enregistrée (DD §4.2).
    public EmailToken(EmailTokenType type, string tokenHash, DateTime expiresAt, Guid userId, string? newEmail = null)
    {
        Type = EntityChecks.RequireDefined(type, nameof(type));
        TokenHash = EntityChecks.RequireTokenHash(tokenHash, nameof(tokenHash));
        UserId = EntityChecks.RequireId(userId, nameof(userId));
        ExpiresAt = expiresAt;

        if ((type == EmailTokenType.EmailChange) != (newEmail != null)
            || (newEmail != null && (!EmailAddressRules.IsValid(newEmail) || newEmail != EmailAddressRules.Normalize(newEmail))))
        {
            throw new ArgumentException("Seul un lien de changement d'adresse porte une nouvelle adresse valable.", nameof(newEmail));
        }

        NewEmail = newEmail;
    }

    // id_jeton
    public Guid Id { get; internal init; } = Guid.NewGuid();

    // type_jeton
    public EmailTokenType Type { get; internal init; }

    // empreinte_jeton : empreinte SHA-256 du jeton, jamais le jeton lui-même.
    public string TokenHash { get; internal init; } = string.Empty;

    // date_expiration_jeton
    public DateTime ExpiresAt { get; internal init; }

    // date_utilisation_jeton : vide tant que le lien n'a pas servi.
    public DateTime? UsedAt
    {
        get => usedAt;
        internal init => usedAt = value;
    }

    // nouvel_email : seulement pour un changement d'adresse e-mail.
    public string? NewEmail { get; internal init; }

    // nb_essais_jeton : les essais du mot de passe sur un lien qui le demande (confirmation de l'inscription, changement
    // d'adresse, désactivation de la double authentification), 5 au plus. Les autres liens ne les comptent pas (DD §4.2).
    public short PasswordTryCount
    {
        get => passwordTryCount;
        internal init => passwordTryCount = value;
    }

    // id_utilisateur
    public Guid UserId { get; internal init; }

    // Règle commune à tous les liens envoyés par e-mail (SS §2) :
    // renvoie vrai si le lien n'a pas encore servi et n'a pas expiré. Le lien expire à sa date de fin exacte.
    public bool CanBeUsedAt(DateTime now)
    {
        return usedAt == null && ExpiresAt > now;
    }

    // Le nombre d'essais du mot de passe sur un lien qui le demande (DD §4.2).
    public const short MaximumPasswordTries = 5;

    // Renvoie vrai si un lien de ce type demande le mot de passe, et compte donc ses essais.
    public static bool AsksForPassword(EmailTokenType type)
    {
        return type is EmailTokenType.SignupConfirmation or EmailTokenType.EmailChange or EmailTokenType.TwoFactorDeactivation;
    }

    // Renvoie vrai s'il reste au lien au moins un essai du mot de passe. Un lien qui ne compte pas ses essais en a toujours.
    public bool HasPasswordTriesLeft()
    {
        return passwordTryCount < MaximumPasswordTries;
    }

    // Compte un essai du mot de passe sur ce lien, avant même de le vérifier : des essais simultanés ne peuvent donc pas en
    // vérifier plus de 5 (DD §4.2). Seul un lien qui demande le mot de passe compte ses essais.
    public void CountPasswordTry()
    {
        if (!AsksForPassword(Type))
        {
            throw new InvalidOperationException("Ce lien ne demande pas le mot de passe : il ne compte aucun essai.");
        }

        if (!HasPasswordTriesLeft())
        {
            throw new InvalidOperationException("Ce lien a déjà fait tous ses essais.");
        }

        passwordTryCount = (short)(passwordTryCount + 1);
    }

    // Note que le lien vient de servir. Un lien ne sert qu'une seule fois (SS §2).
    public void MarkAsUsed(DateTime now)
    {
        if (usedAt != null)
        {
            throw new InvalidOperationException("Ce lien a déjà servi : il ne peut plus servir.");
        }

        usedAt = now;
    }
}
