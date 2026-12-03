namespace WalletFlow.Application.DataExport;

// Résultat d'un téléchargement des données : toujours une seule des formes écrites dans ce fichier.
public abstract class DataExportResult
{
    // Constructeur privé : aucune autre forme ne peut être créée en dehors de ce fichier.
    private DataExportResult()
    {
    }

    // Les données du compte, et le moment où elles ont été lues.
    public sealed class Exported : DataExportResult
    {
        public required AccountData Data { get; init; }
        public required DateTime ExportedAt { get; init; }
    }

    // La connexion à Keycloak date de plus de 5 minutes : l'utilisateur doit d'abord se reconnecter.
    public sealed class ReauthenticationRequired : DataExportResult
    {
    }

    // L'utilisateur a déjà fait 3 essais dans l'heure (SS §6).
    public sealed class TooManyExports : DataExportResult
    {
    }

    // Le compte a été effacé pendant la requête.
    public sealed class AccountGone : DataExportResult
    {
    }
}
