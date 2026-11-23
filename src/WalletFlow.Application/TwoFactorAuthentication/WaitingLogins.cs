using WalletFlow.Application.Security;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Les connexions qui attendent leur code (SS §2) : leur jeton, remis au navigateur dans un cookie, et leur ligne en base, que
// seule l'empreinte de ce jeton retrouve. Chaque écriture se fait même si le client raccroche : un essai déjà compté reste compté.
public class WaitingLogins
{
    private readonly IWaitingLoginStore waitingLoginStore;
    private readonly ISecureTokenGenerator tokenGenerator;

    // Reçoit les connexions en attente et la création des jetons.
    public WaitingLogins(IWaitingLoginStore waitingLoginStore, ISecureTokenGenerator tokenGenerator)
    {
        this.waitingLoginStore = waitingLoginStore;
        this.tokenGenerator = tokenGenerator;
    }

    // Met ce compte en attente de son code, avec l'empreinte du mot de passe vérifié, et renvoie le jeton de cette attente.
    public async Task<string> StartAsync(Guid accountId, string checkedPasswordHash)
    {
        var waitingLoginToken = tokenGenerator.GenerateToken();
        await waitingLoginStore.SaveAsync(waitingLoginToken.Hash, accountId, PasswordHashFingerprint.Of(checkedPasswordHash), CancellationToken.None);

        return waitingLoginToken.Token;
    }

    // Compte un essai de code de plus et donne la connexion, avant même de vérifier le code. Renvoie null si elle n'existe pas,
    // si elle a expiré, ou si ses 5 essais sont déjà pris.
    public async Task<WaitingLogin?> TryCountCodeAttemptAsync(string waitingLoginToken)
    {
        return await waitingLoginStore.TryCountCodeAttemptAsync(tokenGenerator.HashToken(waitingLoginToken), CancellationToken.None);
    }

    // Oublie la connexion en attente. Ne fait rien si elle n'existe plus.
    public async Task ForgetAsync(string waitingLoginToken)
    {
        await waitingLoginStore.RemoveAsync(tokenGenerator.HashToken(waitingLoginToken), CancellationToken.None);
    }
}
