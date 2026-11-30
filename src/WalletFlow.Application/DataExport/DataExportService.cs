using WalletFlow.Application.AccountSettings;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.DataExport;

// Cas d'utilisation : l'utilisateur connecté télécharge toutes ses données dans un fichier (GR Compte, droit à la portabilité
// du RGPD ; SS §2 et §6). C'est une action sensible : elle redemande le mot de passe, et un code si la double authentification
// est activée, sinon un voleur de session repartirait avec tout en un clic. Chaque essai compte dans la limite de 3 par heure,
// bon ou mauvais : une session volée ne peut donc pas essayer plus de 3 mots de passe par heure. Chaque téléchargement est noté
// au journal, et chaque refus aussi (SS §11).
public class DataExportService
{
    private readonly IDataExportRepository exportRepository;
    private readonly IAttemptCounter attemptCounter;
    private readonly DatabaseChangesSavingService savingService;
    private readonly SecurityJournalService securityJournal;
    private readonly AccountIdentityCheckingService identityChecking;
    private readonly TimeProvider clock;

    // Reçoit les outils dont le téléchargement a besoin.
    public DataExportService(
        IDataExportRepository exportRepository,
        IAttemptCounter attemptCounter,
        DatabaseChangesSavingService savingService,
        SecurityJournalService securityJournal,
        AccountIdentityCheckingService identityChecking,
        TimeProvider clock)
    {
        this.exportRepository = exportRepository;
        this.attemptCounter = attemptCounter;
        this.savingService = savingService;
        this.securityJournal = securityJournal;
        this.identityChecking = identityChecking;
        this.clock = clock;
    }

    // Compte l'essai, vérifie l'identité, note le téléchargement au journal, puis lit les données. Elles ne sont lues qu'une fois
    // le téléchargement noté, et le code de secours dépensé s'il en a servi un.
    public async Task<DataExportResult> ExportAsync(DataExportAttempt attempt, CancellationToken cancellationToken = default)
    {
        if (!(await attemptCounter.TryCountAsync(AttemptLimits.DataExportPerUser, attempt.UserId.ToString(), cancellationToken)).IsAccepted)
        {
            return new DataExportResult.TooManyExports();
        }

        var account = await identityChecking.FindAccountAsync(attempt.UserId, cancellationToken);
        if (account == null)
        {
            return new DataExportResult.AccountGone();
        }

        var check = await identityChecking.CheckAsync(account, attempt.Password, attempt.Code, SecurityEventType.DataExport, attempt.IpAddress, cancellationToken);
        if (check.IsLimitReached)
        {
            return new DataExportResult.TooManyPasswordChecks();
        }

        if (check.Identity is not CheckedIdentity identity)
        {
            return AnswerRefusal(check.IsTwoFactorEnabled);
        }

        if (!await savingService.SaveWithRetriesAsync(() => PrepareRecordAsync(identity, cancellationToken), false, cancellationToken))
        {
            await identityChecking.RecordRefusalAsync(identity, SecurityEventType.DataExport);
            return AnswerRefusal(identity.IsTwoFactorEnabled);
        }

        var data = await exportRepository.ReadAsync(account.Id, cancellationToken);
        if (data == null)
        {
            return new DataExportResult.AccountGone();
        }

        return new DataExportResult.Exported { Data = data, ExportedAt = clock.GetUtcNow().UtcDateTime };
    }

    // Un passage : prépare l'usage du code s'il en a servi un, sur le compte relu et inchangé, puis le téléchargement au journal :
    // le code n'est dépensé que si le téléchargement a lieu.
    private async Task<PreparedChanges<bool>> PrepareRecordAsync(CheckedIdentity identity, CancellationToken cancellationToken = default)
    {
        if (!await identityChecking.TryPrepareCodeUseAloneAsync(identity, cancellationToken))
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        securityJournal.PrepareEvent(SecurityEventType.DataExport, SecurityEventResult.Success, identity.UserId, identity.IpAddress);

        return PreparedChanges<bool>.SaveThenReturn(true);
    }

    // Avec la double authentification, un mauvais mot de passe et un mauvais code reçoivent le même refus.
    private static DataExportResult AnswerRefusal(bool isTwoFactorEnabled)
    {
        return isTwoFactorEnabled ? new DataExportResult.WrongPasswordOrCode() : new DataExportResult.WrongPassword();
    }
}
