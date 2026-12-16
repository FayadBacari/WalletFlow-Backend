using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Users.Domain;

namespace WalletFlow.Users.Application.Ports;

// Transaction du module Users.
public interface IUniteDeTravailUsers : IUniteDeTravail;

// Profils, toujours au nom de l'utilisateur courant.
public interface IDepotUtilisateurs
{
    // Profil de l'utilisateur courant, ou null s'il n'existe pas encore.
    Task<Utilisateur?> LireCourantAsync(CancellationToken annulation);

    // Crée le profil s'il n'existe pas encore ; deux premières requêtes simultanées n'en créent qu'un.
    Task CreerSiAbsentAsync(Utilisateur utilisateur, CancellationToken annulation);
}

// Comptes du fournisseur d'identité (Keycloak).
public interface IAdministrationIdentites
{
    // Vrai si le compte existe encore ; ServiceExterneIndisponibleException si Keycloak ne peut pas répondre.
    Task<bool> CompteExisteAsync(string subKeycloak, CancellationToken annulation);

    // Supprime le compte ; un compte déjà absent n'est pas une erreur.
    Task SupprimerCompteAsync(string subKeycloak, CancellationToken annulation);
}

// Traitements qui parcourent tous les profils (rôle walletflow_systeme).
public interface IRegistreUtilisateurs
{
    // Utilisateurs sans connexion depuis « limite » et pas encore prévenus.
    Task<IReadOnlyList<Guid>> LireAPrevenirAsync(DateTimeOffset limite, CancellationToken annulation);

    // Note que l'utilisateur a été prévenu.
    Task MarquerPrevenuAsync(Guid idUtilisateur, DateTimeOffset maintenant, CancellationToken annulation);

    // Utilisateurs sans connexion depuis « limite » et prévenus avant « prevenusAvant ».
    Task<IReadOnlyList<Guid>> LireASupprimerAsync(DateTimeOffset limite, DateTimeOffset prevenusAvant, CancellationToken annulation);

    // Pose la marque de suppression si elle manque ; vrai si elle vient d'être posée. Passe par le rôle système :
    // un traitement sans requête de l'utilisateur n'a pas son sub, que la politique d'écriture du profil exige.
    Task<bool> MarquerSuppressionAsync(Guid idUtilisateur, DateTimeOffset maintenant, CancellationToken annulation);

    // Suppressions demandées avant « avant » et pas encore terminées (reprise).
    Task<IReadOnlyList<Guid>> LireSuppressionsEnSouffranceAsync(DateTimeOffset avant, CancellationToken annulation);

    // Supprime le profil, dernière étape de la suppression du compte.
    Task SupprimerProfilAsync(Guid idUtilisateur, CancellationToken annulation);
}

// Réglages des conditions générales (RG-USR-05).
public sealed class OptionsCgu
{
    public string VersionCourante { get; set; } = string.Empty;
}
