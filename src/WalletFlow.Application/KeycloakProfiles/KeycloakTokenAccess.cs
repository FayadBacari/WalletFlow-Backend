namespace WalletFlow.Application.KeycloakProfiles;

// Ce que donne un jeton de Keycloak déjà vérifié, une fois relié au profil : toujours une seule des formes écrites dans ce
// fichier (GR Auth, GR Suppression).
public abstract class KeycloakTokenAccess
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private KeycloakTokenAccess()
    {
    }

    // Aucun profil n'est encore relié à ce compte Keycloak : seule la création du profil est permise.
    public sealed class NoProfile : KeycloakTokenAccess
    {
    }

    // Le profil est trouvé : la requête est faite en son nom. Une demande de suppression plus ancienne que la connexion qui a
    // donné le jeton vient d'être annulée. IsInstallationKnown dit si l'installation de l'application qui envoie la requête est
    // enregistrée pour ce compte : sinon, seul son enregistrement est permis.
    public sealed class Granted : KeycloakTokenAccess
    {
        public required Guid UserId { get; init; }
        public required bool HasCancelledDeletion { get; init; }
        public required bool IsInstallationKnown { get; init; }
    }

    // La suppression du compte a été demandée après la connexion qui a donné ce jeton : il ne sert plus. Seule une nouvelle
    // connexion peut annuler la demande (GR Suppression).
    public sealed class ReauthenticationRequired : KeycloakTokenAccess
    {
    }

    // La suppression du compte est demandée depuis 30 jours : elle ne s'annule plus, et le compte attend son effacement
    // définitif (GR Suppression). Aucun jeton ne sert plus, même né d'une connexion plus récente.
    public sealed class ErasureDue : KeycloakTokenAccess
    {
    }
}
