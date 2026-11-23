using WalletFlow.Application.BankConnections;
using WalletFlow.Application.TwoFactorAuthentication;

namespace WalletFlow.Application.Security;

// Cas d'utilisation : efface ce qui attendait en base et n'a plus cours (connexions qui attendaient leur code, secrets
// d'activation de la double authentification, autorisations bancaires commencées), et les essais comptés par les limites de
// débit qu'aucune fenêtre ne compte plus (SS §6). Rien de tout cela ne sert plus : le garder ne ferait que grossir la base.
public class WaitingStateCleanupService
{
    private readonly IWaitingLoginStore waitingLoginStore;
    private readonly IWaitingSecretStore waitingSecretStore;
    private readonly IBankAuthorizationStore authorizationStore;
    private readonly IAttemptCounter attemptCounter;

    // Reçoit les connexions en attente, les secrets en attente, les autorisations bancaires commencées et les essais comptés.
    public WaitingStateCleanupService(
        IWaitingLoginStore waitingLoginStore,
        IWaitingSecretStore waitingSecretStore,
        IBankAuthorizationStore authorizationStore,
        IAttemptCounter attemptCounter)
    {
        this.waitingLoginStore = waitingLoginStore;
        this.waitingSecretStore = waitingSecretStore;
        this.authorizationStore = authorizationStore;
        this.attemptCounter = attemptCounter;
    }

    // Efface tout ce qui n'a plus cours, et renvoie le nombre de lignes effacées.
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        return await waitingLoginStore.DeleteExpiredAsync(cancellationToken)
            + await waitingSecretStore.DeleteExpiredAsync(cancellationToken)
            + await authorizationStore.DeleteExpiredAsync(cancellationToken)
            + await attemptCounter.DeleteOldAttemptsAsync(cancellationToken);
    }
}
