using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.DataExport;

// Cas d'utilisation : l'utilisateur connecté télécharge toutes ses données dans un fichier (GR Compte, droit à la portabilité
// du RGPD ; SS §2 et §6). C'est une action sensible : la personne vient de se reconnecter chez Keycloak, il y a moins de 5
// minutes, sinon un voleur de jeton repartirait avec tout. Chaque essai compte dans la limite de 3 par heure, et chaque
// téléchargement est noté au journal (SS §11).
public class DataExportService
{
    private readonly IDataExportRepository exportRepository;
    private readonly IAttemptCounter attemptCounter;
    private readonly IUserAccountRepository accountRepository;
    private readonly SecurityJournalService securityJournal;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly TimeProvider clock;

    // Reçoit les outils dont le téléchargement a besoin.
    public DataExportService(
        IDataExportRepository exportRepository,
        IAttemptCounter attemptCounter,
        IUserAccountRepository accountRepository,
        SecurityJournalService securityJournal,
        IKeycloakAccounts keycloakAccounts,
        TimeProvider clock)
    {
        this.exportRepository = exportRepository;
        this.attemptCounter = attemptCounter;
        this.accountRepository = accountRepository;
        this.securityJournal = securityJournal;
        this.keycloakAccounts = keycloakAccounts;
        this.clock = clock;
    }

    // Compte l'essai, vérifie que la connexion est récente, lit chez Keycloak la double authentification, note le téléchargement
    // au journal, puis lit les données. Elles ne sont lues qu'une fois le téléchargement noté.
    public async Task<DataExportResult> ExportAsync(DataExportAttempt attempt, CancellationToken cancellationToken = default)
    {
        if (!(await attemptCounter.TryCountAsync(AttemptLimits.DataExportPerUser, attempt.UserId.ToString(), cancellationToken)).IsAccepted)
        {
            return new DataExportResult.TooManyExports();
        }

        var account = await accountRepository.FindByIdAsync(attempt.UserId, cancellationToken);
        if (account == null)
        {
            return new DataExportResult.AccountGone();
        }

        if (!RecentLoginRules.IsRecent(attempt.KeycloakLoginAt, clock.GetUtcNow().UtcDateTime))
        {
            return new DataExportResult.ReauthenticationRequired();
        }

        // La double authentification se lit chez Keycloak avant de noter le téléchargement : s'il ne répond pas, la requête finit
        // en 503 sans rien noter, et le fichier ne dit jamais faux.
        var keycloakState = await keycloakAccounts.FindAsync(account.KeycloakSubject, cancellationToken);
        if (keycloakState == null)
        {
            return new DataExportResult.AccountGone();
        }

        await securityJournal.SaveEventNowAsync(SecurityEventType.DataExport, SecurityEventResult.Success, account.Id, attempt.IpAddress);

        var data = await exportRepository.ReadAsync(account.Id, cancellationToken);
        if (data == null)
        {
            return new DataExportResult.AccountGone();
        }

        data = data with { Profile = data.Profile with { IsTwoFactorEnabled = keycloakState.IsTwoFactorEnabled } };

        return new DataExportResult.Exported { Data = data, ExportedAt = clock.GetUtcNow().UtcDateTime };
    }
}
