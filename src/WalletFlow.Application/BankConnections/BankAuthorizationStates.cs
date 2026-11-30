using WalletFlow.Application.Security;

namespace WalletFlow.Application.BankConnections;

// Le paramètre state des autorisations bancaires (SS §7) : aléatoire, remis à la banque au début de l'autorisation, et rendu par
// elle au retour. Seule son empreinte est gardée en base (voir IBankAuthorizationStore), et il ne sert qu'une fois.
public class BankAuthorizationStates
{
    private readonly IBankAuthorizationStore authorizationStore;
    private readonly ISecureTokenGenerator tokenGenerator;

    // Reçoit les autorisations commencées et la création des jetons.
    public BankAuthorizationStates(IBankAuthorizationStore authorizationStore, ISecureTokenGenerator tokenGenerator)
    {
        this.authorizationStore = authorizationStore;
        this.tokenGenerator = tokenGenerator;
    }

    // Garde l'autorisation commencée et renvoie le state à donner à la banque. Renvoie null si la connexion à renouveler n'existe
    // plus, ou n'est pas à cet utilisateur : rien n'est alors gardé.
    public async Task<string?> TryStartAsync(PendingBankAuthorization authorization, CancellationToken cancellationToken = default)
    {
        var state = tokenGenerator.GenerateToken();

        return await authorizationStore.SaveAsync(state.Hash, authorization, cancellationToken) ? state.Token : null;
    }

    // Reprend l'autorisation de ce state, une seule fois, si elle n'a pas expiré et si elle est à cet utilisateur. Sinon null. Le
    // state présenté est oublié dans tous les cas, même si le client raccroche.
    public async Task<PendingBankAuthorization?> TryTakeAsync(string state, Guid userId)
    {
        return await authorizationStore.TryTakeAsync(tokenGenerator.HashToken(state), userId, CancellationToken.None);
    }
}
