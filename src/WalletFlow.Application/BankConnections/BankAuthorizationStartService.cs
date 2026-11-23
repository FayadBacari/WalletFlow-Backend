using WalletFlow.Application.Configuration;
using WalletFlow.Application.Security;
using WalletFlow.Domain.AccountsAndCategories;

namespace WalletFlow.Application.BankConnections;

// Cas d'utilisation : l'utilisateur connecté commence l'autorisation de sa banque, pour la connecter ou la renouveler (GR Comptes).
// La connexion se lance toujours depuis WalletFlow, avec un paramètre state aléatoire lié à son compte (SS §7).
public class BankAuthorizationStartService
{
    // La page fixe du site où la banque renvoie l'utilisateur (SS §7).
    public const string ReturnPagePath = "/bank-callback";

    private readonly IBankDataProvider bankProvider;
    private readonly IBankConnectionRepository connectionRepository;
    private readonly BankAuthorizationStates authorizationStates;
    private readonly PublicWebsiteSettings websiteSettings;
    private readonly TimeProvider clock;

    // Reçoit le prestataire, l'accès aux connexions, les states des autorisations commencées, l'adresse du site et l'horloge.
    public BankAuthorizationStartService(
        IBankDataProvider bankProvider,
        IBankConnectionRepository connectionRepository,
        BankAuthorizationStates authorizationStates,
        PublicWebsiteSettings websiteSettings,
        TimeProvider clock)
    {
        this.bankProvider = bankProvider;
        this.connectionRepository = connectionRepository;
        this.authorizationStates = authorizationStates;
        this.websiteSettings = websiteSettings;
        this.clock = clock;
    }

    // Commence l'autorisation d'une nouvelle banque, choisie dans la liste du prestataire.
    public async Task<BankAuthorizationStartResult> StartNewAsync(Guid userId, string? bankName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(bankName))
        {
            return new BankAuthorizationStartResult.UnknownBank();
        }

        return await StartAsync(userId, bankName, null, cancellationToken);
    }

    // Commence le renouvellement d'une connexion de l'utilisateur, auprès de la même banque (GR Comptes).
    public async Task<BankAuthorizationStartResult> StartRenewalAsync(Guid userId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        var connection = await connectionRepository.FindConnectionAsync(userId, connectionId, cancellationToken);

        if (connection == null)
        {
            return new BankAuthorizationStartResult.NotFound();
        }

        return await StartAsync(userId, connection.BankName, connection.Id, cancellationToken);
    }

    // Demande l'autorisation la plus longue que la banque accepte, jusqu'à 180 jours, et garde le state 15 minutes.
    private async Task<BankAuthorizationStartResult> StartAsync(Guid userId, string bankName, Guid? renewedConnectionId, CancellationToken cancellationToken = default)
    {
        try
        {
            var banks = await bankProvider.ListBanksAsync(cancellationToken);
            var bank = banks.FirstOrDefault(provided => provided.Name == bankName);

            if (bank == null)
            {
                return new BankAuthorizationStartResult.UnknownBank();
            }

            var now = clock.GetUtcNow().UtcDateTime;
            // La connexion à renouveler a pu être supprimée depuis sa lecture : il n'y a plus rien à renouveler.
            var state = await authorizationStates.TryStartAsync(new PendingBankAuthorization(userId, bank.Name, renewedConnectionId), cancellationToken);
            if (state == null)
            {
                return new BankAuthorizationStartResult.NotFound();
            }

            var bankAddress = await bankProvider.StartAuthorizationAsync(new BankAuthorizationRequest(
                bank.Name,
                BankConnectionRules.ChooseAuthorizationEnd(now, bank.MaximumAuthorization),
                state,
                websiteSettings.BuildPageAddress(ReturnPagePath)),
                cancellationToken);

            return new BankAuthorizationStartResult.Started { BankAddress = bankAddress };
        }
        catch (BankProviderException)
        {
            return new BankAuthorizationStartResult.ProviderUnavailable();
        }
    }
}
