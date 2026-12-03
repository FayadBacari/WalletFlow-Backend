using WalletFlow.Application.BankConnections;

namespace WalletFlow.Application.Security;

// Cas d'utilisation : efface ce qui attendait en base et n'a plus cours (autorisations bancaires commencées), et les essais
// comptés par les limites de débit qu'aucune fenêtre ne compte plus (SS §6). Rien de tout cela ne sert plus : le garder ne ferait que grossir la base.
public class WaitingStateCleanupService
{
    private readonly IBankAuthorizationStore authorizationStore;
    private readonly IAttemptCounter attemptCounter;

    // Reçoit les autorisations bancaires commencées et les essais comptés.
    public WaitingStateCleanupService(
        IBankAuthorizationStore authorizationStore,
        IAttemptCounter attemptCounter)
    {
        this.authorizationStore = authorizationStore;
        this.attemptCounter = attemptCounter;
    }

    // Efface tout ce qui n'a plus cours, et renvoie le nombre de lignes effacées.
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default)
    {
        return await authorizationStore.DeleteExpiredAsync(cancellationToken)
            + await attemptCounter.DeleteOldAttemptsAsync(cancellationToken);
    }
}
