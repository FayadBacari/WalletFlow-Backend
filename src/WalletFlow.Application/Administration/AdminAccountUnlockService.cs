using System.Net;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Administration;

// Cas d'utilisation : l'administrateur débloque un compte (GR Admin). Le blocage est chez Keycloak, qui le lève, sans connecter
// personne. Il est noté deux fois au journal : comme un déblocage du compte, et comme une action de l'administrateur sur ce
// compte (SS §11).
public class AdminAccountUnlockService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly DatabaseChangesSavingService savingService;
    private readonly SecurityJournalService securityJournal;

    // Reçoit l'accès aux comptes, les comptes de Keycloak, l'enregistrement avec réessai et le journal de sécurité.
    public AdminAccountUnlockService(
        IUserAccountRepository accountRepository,
        IKeycloakAccounts keycloakAccounts,
        DatabaseChangesSavingService savingService,
        SecurityJournalService securityJournal)
    {
        this.accountRepository = accountRepository;
        this.keycloakAccounts = keycloakAccounts;
        this.savingService = savingService;
        this.securityJournal = securityJournal;
    }

    // Débloque le compte s'il est bloqué. Si une autre requête change le compte entre-temps, il est relu et tout recommence.
    public async Task<AdminAccountUnlockResult> UnlockAsync(Guid administratorId, Guid accountId, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(
            () => PrepareUnlockAsync(administratorId, accountId, ipAddress, cancellationToken),
            new AdminAccountUnlockResult.NotSaved(),
            cancellationToken);
    }

    // Un passage : lit le compte et son blocage chez Keycloak, le lève, puis prépare ses deux événements du journal. Si le
    // passage recommence, le blocage est déjà levé : la vue relue le dit.
    private async Task<PreparedChanges<AdminAccountUnlockResult>> PrepareUnlockAsync(Guid administratorId, Guid accountId, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(accountId, cancellationToken);
        var keycloakState = account == null ? null : await keycloakAccounts.FindAsync(account.KeycloakSubject, cancellationToken);
        if (account == null || keycloakState == null)
        {
            return PreparedChanges<AdminAccountUnlockResult>.NothingToSave(new AdminAccountUnlockResult.NotFound());
        }

        if (!keycloakState.IsLocked)
        {
            return PreparedChanges<AdminAccountUnlockResult>.NothingToSave(new AdminAccountUnlockResult.NotLocked());
        }

        await keycloakAccounts.UnlockAsync(account.KeycloakSubject, cancellationToken);
        securityJournal.PrepareEvent(SecurityEventType.Unlock, SecurityEventResult.Success, account.Id, ipAddress);
        securityJournal.PrepareAdminAction(administratorId, account.Id, ipAddress);
        var unlockedState = await keycloakAccounts.FindAsync(account.KeycloakSubject, cancellationToken) ?? keycloakState;

        return PreparedChanges<AdminAccountUnlockResult>.SaveThenReturn(
            new AdminAccountUnlockResult.Unlocked { Account = AdminAccountView.Create(account, unlockedState) });
    }
}
