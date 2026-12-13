using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Users.Domain;

// Profil applicatif d'un compte Keycloak (RG-USR-05, RG-USR-06, RG-ALE-08, RG-RGPD-02, RG-RGPD-04).
public sealed class Utilisateur
{
    // Durée en deçà de laquelle une nouvelle visite ne met pas à jour la date de dernière connexion.
    private static readonly TimeSpan PrecisionConnexion = TimeSpan.FromHours(1);

    // Ancienneté maximale de l'authentification pour supprimer le compte (RG-RGPD-02).
    private static readonly TimeSpan AuthentificationRecente = TimeSpan.FromMinutes(5);

    private Utilisateur()
    {
    }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public string SubKeycloak { get; private set; } = string.Empty;

    public string Email { get; private set; } = string.Empty;

    public string? VersionCgu { get; private set; }

    public DateTimeOffset? CguAccepteesLe { get; private set; }

    public bool AlertesEmail { get; private set; }

    public DateTimeOffset CreeLe { get; private set; }

    public DateTimeOffset DerniereConnexionLe { get; private set; }

    public DateTimeOffset? InactiviteSignaleeLe { get; private set; }

    public DateTimeOffset? SuppressionDemandeeLe { get; private set; }

    public bool SuppressionDemandee => SuppressionDemandeeLe is not null;

    // Crée le profil à la première utilisation (RG-USR-06) ; l'envoi des alertes par e-mail est actif par défaut (RG-ALE-08).
    public static Resultat<Utilisateur> Creer(IdUtilisateur id, string sub, string email, DateTimeOffset maintenant)
    {
        if (string.IsNullOrWhiteSpace(sub) || sub.Length > 255)
        {
            return Erreur.Interdit("jeton-invalide", "Le jeton ne désigne pas d'utilisateur.");
        }

        if (!EmailValide(email))
        {
            return Erreur.Interdit("email-invalide", "L'adresse e-mail du compte n'est pas valide.");
        }

        return new Utilisateur
        {
            IdUtilisateur = id,
            SubKeycloak = sub,
            Email = email,
            AlertesEmail = true,
            CreeLe = maintenant,
            DerniereConnexionLe = maintenant,
        };
    }

    // Enregistre une visite : copie de l'adresse e-mail à jour (RG-USR-06) et date de dernière connexion,
    // qui annule un avertissement d'inactivité (RG-RGPD-04). Vrai si le profil a changé.
    public bool EnregistrerVisite(string email, DateTimeOffset maintenant)
    {
        var change = false;
        if (EmailValide(email) && !string.Equals(Email, email, StringComparison.Ordinal))
        {
            Email = email;
            change = true;
        }

        if (maintenant - DerniereConnexionLe >= PrecisionConnexion)
        {
            DerniereConnexionLe = maintenant;
            change = true;
        }

        if (InactiviteSignaleeLe is not null)
        {
            InactiviteSignaleeLe = null;
            change = true;
        }

        return change;
    }

    // Vrai si l'utilisateur doit accepter la version en vigueur des CGU pour continuer (RG-USR-05).
    public bool DoitAccepterCgu(string versionCourante) => !string.Equals(VersionCgu, versionCourante, StringComparison.Ordinal);

    // Accepte la version en vigueur des CGU, et seulement elle (RG-USR-05).
    public Resultat AccepterCgu(string version, string versionCourante, DateTimeOffset maintenant)
    {
        if (!string.Equals(version, versionCourante, StringComparison.Ordinal))
        {
            return Erreur.Conflit("version-cgu-perimee", "Cette version des conditions générales n'est plus en vigueur.");
        }

        VersionCgu = version;
        CguAccepteesLe = maintenant;
        return Resultat.Succes();
    }

    // Active ou coupe l'envoi des alertes par e-mail (RG-ALE-08).
    public void ChangerAlertesEmail(bool actif) => AlertesEmail = actif;

    // Demande la suppression du compte, après une authentification de moins de 5 minutes (RG-RGPD-02).
    // Une seconde demande ne change rien.
    public Resultat DemanderSuppression(DateTimeOffset authentifieLe, DateTimeOffset maintenant)
    {
        if (maintenant - authentifieLe > AuthentificationRecente || authentifieLe > maintenant.AddMinutes(1))
        {
            return Erreur.Interdit(
                "authentification-trop-ancienne",
                "Reconnectez-vous pour confirmer la suppression de votre compte.");
        }

        SuppressionDemandeeLe ??= maintenant;
        return Resultat.Succes();
    }

    // Marque la suppression engagée sans condition (inactivité, RG-RGPD-04) : les autres modules cessent dès lors
    // de produire des données pour ce compte. Une seconde marque ne change rien.
    public void MarquerSuppression(DateTimeOffset maintenant) => SuppressionDemandeeLe ??= maintenant;

    // Adresse e-mail acceptée par la base : 3 à 320 caractères, avec un @ qui n'est pas en tête.
    public static bool EmailValide(string? email) =>
        email is { Length: >= 3 and <= 320 } && email.IndexOf('@', StringComparison.Ordinal) > 0;
}
