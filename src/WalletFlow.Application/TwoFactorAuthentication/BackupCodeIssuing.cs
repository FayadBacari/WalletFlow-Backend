using WalletFlow.Application.Security;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Émet les 10 codes de secours d'une activation (GR Auth, SS §2) : chacun est tiré au hasard, puis haché comme un mot de passe,
// avec le sel du compte. Seules les empreintes vont en base ; les codes eux-mêmes ne sont remis qu'une fois, à l'utilisateur.
public class BackupCodeIssuing
{
    private readonly ISecureTokenGenerator tokenGenerator;
    private readonly IBackupCodeHasher backupCodeHasher;

    // Reçoit le tirage au hasard et le hachage des codes de secours.
    public BackupCodeIssuing(ISecureTokenGenerator tokenGenerator, IBackupCodeHasher backupCodeHasher)
    {
        this.tokenGenerator = tokenGenerator;
        this.backupCodeHasher = backupCodeHasher;
    }

    // Tire les codes de ce compte et les hache. Le hachage est lent : l'appelant le fait avant de lire le compte, pour que
    // l'écriture suive de près la lecture.
    public async Task<IssuedBackupCodes> IssueAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var displayedCodes = new List<string>();
        var savedCodes = new List<BackupCode>();

        for (var codeNumber = 1; codeNumber <= TwoFactorAuthenticationRules.BackupCodesPerActivation; codeNumber++)
        {
            var cleanedCode = tokenGenerator.GenerateBackupCode();
            displayedCodes.Add(TwoFactorAuthenticationRules.FormatBackupCode(cleanedCode));
            savedCodes.Add(new BackupCode(await backupCodeHasher.HashAsync(cleanedCode, accountId, cancellationToken), accountId));
        }

        return new IssuedBackupCodes(displayedCodes, savedCodes);
    }
}

// Les codes de secours émis : comme ils sont remis à l'utilisateur, et leurs empreintes à enregistrer.
public sealed class IssuedBackupCodes(List<string> displayedCodes, List<BackupCode> savedCodes)
{
    public List<string> DisplayedCodes { get; } = displayedCodes;
    public List<BackupCode> SavedCodes { get; } = savedCodes;
}
