namespace WalletFlow.Application.TwoFactorAuthentication;

// Le secret d'une activation de la double authentification (GR Auth, SS §2 et §7) : tiré au hasard et remis à l'utilisateur,
// il attend le premier code, chiffré en base (voir IWaitingSecretStore), puis il est chiffré pour le compte une fois activé.
public class ActivationSecrets
{
    private readonly IAuthenticatorCodeTool authenticatorCodeTool;
    private readonly IWaitingSecretStore waitingSecretStore;
    private readonly ITotpSecretProtector secretProtector;

    // Reçoit l'outil des codes de l'application, les secrets en attente et le chiffrement des secrets.
    public ActivationSecrets(IAuthenticatorCodeTool authenticatorCodeTool, IWaitingSecretStore waitingSecretStore, ITotpSecretProtector secretProtector)
    {
        this.authenticatorCodeTool = authenticatorCodeTool;
        this.waitingSecretStore = waitingSecretStore;
        this.secretProtector = secretProtector;
    }

    // Tire un nouveau secret pour ce compte, le met en attente du premier code, et donne le lien qui l'ajoute à l'application.
    // Un nouveau secret remplace le précédent.
    public async Task<StartedSecret> StartAsync(Guid accountId, string email, CancellationToken cancellationToken = default)
    {
        var secret = authenticatorCodeTool.GenerateSecret();
        await waitingSecretStore.SaveAsync(accountId, secret, cancellationToken);

        return new StartedSecret(secret, authenticatorCodeTool.BuildSetupLink(secret, email));
    }

    // Donne le secret qui attend le premier code, ou null s'il n'y en a pas, ou s'il a expiré.
    public async Task<string?> FindWaitingAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        return await waitingSecretStore.FindAsync(accountId, cancellationToken);
    }

    // Chiffre le secret pour le compte qui l'active.
    public string EncryptForAccount(string secret, Guid accountId)
    {
        return secretProtector.Encrypt(secret, accountId);
    }

    // Oublie le secret en attente, même si le client raccroche : il ne doit pas survivre à l'activation.
    public async Task ForgetWaitingAsync(Guid accountId)
    {
        await waitingSecretStore.RemoveAsync(accountId, CancellationToken.None);
    }
}

// Un secret qui vient d'être tiré : le secret lui-même, et le lien qui l'ajoute à l'application d'authentification.
public sealed record StartedSecret(string Secret, string SetupLink);
