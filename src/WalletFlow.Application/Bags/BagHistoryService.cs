namespace WalletFlow.Application.Bags;

// Cas d'utilisation : l'utilisateur connecté voit l'historique des mouvements d'un de ses sacs (GR Sacs),
// les plus récents d'abord, 50 par page, sur 200 pages au plus, comme la recherche des opérations.
public class BagHistoryService
{
    public const int PageSize = 50;
    public const int MaximumPage = 200;

    // Le compte des mouvements s'arrête là, comme celui de la recherche des opérations.
    public const int MaximumTotalCount = MaximumPage * PageSize + 1;

    private readonly IBagRepository bagRepository;

    // Reçoit l'accès aux sacs.
    public BagHistoryService(IBagRepository bagRepository)
    {
        this.bagRepository = bagRepository;
    }

    // Donne la page demandée de l'historique du sac, s'il est à l'utilisateur.
    public async Task<BagHistoryResult> ReadAsync(Guid userId, Guid bagId, int page, CancellationToken cancellationToken = default)
    {
        if (page < 1 || page > MaximumPage)
        {
            return new BagHistoryResult.PageBreaksRules();
        }

        if (await bagRepository.FindAsync(userId, bagId, cancellationToken) == null)
        {
            return new BagHistoryResult.NotFound();
        }

        return new BagHistoryResult.Found { Page = await bagRepository.FindHistoryAsync(userId, bagId, page, PageSize, cancellationToken) };
    }
}
