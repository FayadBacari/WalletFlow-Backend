namespace WalletFlow.Application.BankConnections;

// Cas d'utilisation : la tâche de fond met à jour les connexions jusqu'à 4 fois par jour, sans l'utilisateur (GR Comptes).
// Chaque connexion attend 6 heures entre deux mises à jour en arrière-plan : la banque n'en permet souvent pas plus. La tâche lit
// d'abord la liste, puis met à jour plusieurs connexions à la fois, chacune avec son propre accès à la base.
public class BankBackgroundUpdateService
{
    private readonly IBankConnectionRepository connectionRepository;
    private readonly BankBalanceUpdateService updateService;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux connexions, la mise à jour d'une connexion et l'horloge.
    public BankBackgroundUpdateService(
        IBankConnectionRepository connectionRepository,
        BankBalanceUpdateService updateService,
        TimeProvider clock)
    {
        this.connectionRepository = connectionRepository;
        this.updateService = updateService;
        this.clock = clock;
    }

    // Donne les connexions qui peuvent avoir besoin d'une mise à jour en arrière-plan.
    public async Task<List<Guid>> FindConnectionsToUpdateAsync(CancellationToken cancellationToken = default)
    {
        return await connectionRepository.FindConnectionIdsToUpdateAsync(cancellationToken);
    }

    // Met à jour cette connexion si sa dernière mise à jour en arrière-plan date de 6 heures ou plus. Le départ est noté en base, en
    // une seule écriture : deux instances de l'API ne mettent jamais à jour la même connexion ensemble. Renvoie vrai si la mise à
    // jour a eu lieu.
    public async Task<bool> TryUpdateAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        if (!await connectionRepository.TryStartBackgroundUpdateAsync(connectionId, clock.GetUtcNow().UtcDateTime, cancellationToken))
        {
            return false;
        }

        await updateService.UpdateConnectionAsync(connectionId, null, cancellationToken);
        return true;
    }
}
