using System.Security.Cryptography;
using System.Text;
using WalletFlow.Application.Emails;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.TwoFactorAuthentication;

// Ce qui se revérifie au moment d'enregistrer une connexion ou une action sensible autorisée par la double authentification
// (SS §2) : le secret est toujours celui qui a servi au contrôle, et le code reconnu peut encore servir. Son usage est préparé
// avec l'enregistrement : un code ne sert qu'une fois, même entre deux requêtes simultanées.
public class TwoFactorRecheck
{
    private readonly ITwoFactorAuthenticationRepository twoFactorRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly ITotpSecretProtector secretProtector;

    // Reçoit l'accès aux codes de secours, la file d'e-mails et le chiffrement des secrets.
    public TwoFactorRecheck(ITwoFactorAuthenticationRepository twoFactorRepository, IEmailRequestRepository emailRequests, ITotpSecretProtector secretProtector)
    {
        this.twoFactorRepository = twoFactorRepository;
        this.emailRequests = emailRequests;
        this.secretProtector = secretProtector;
    }

    // Renvoie vrai si les deux textes chiffrés de ce compte portent le même secret, ou si aucun des deux n'existe. Une activation,
    // une désactivation ou une réactivation entre le contrôle et l'enregistrement change le secret. Le texte chiffré, lui, change
    // aussi quand la tâche de rotation rechiffre le même secret avec une nouvelle clé (SS §7) : la comparaison se fait donc sur le
    // secret déchiffré, en temps constant, et un rechiffrement ne fait rien refuser. Un texte qu'aucune clé configurée ne déchiffre
    // ne vaut pas le même secret.
    public bool IsSameSecret(Guid accountId, string? checkedEncryptedSecret, string? currentEncryptedSecret)
    {
        if (checkedEncryptedSecret == null || currentEncryptedSecret == null)
        {
            return checkedEncryptedSecret == currentEncryptedSecret;
        }

        if (checkedEncryptedSecret == currentEncryptedSecret)
        {
            return true;
        }

        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(secretProtector.Decrypt(checkedEncryptedSecret, accountId)),
                Encoding.UTF8.GetBytes(secretProtector.Decrypt(currentEncryptedSecret, accountId)));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return false;
        }
    }

    // Prépare l'usage du code reconnu, s'il y en a un, sur le compte relu par le passage : le pas de temps d'un code de
    // l'application, ou le code de secours avec l'alerte qui l'annonce (GR Notif), datés de ce moment. Renvoie faux si le code ne
    // peut plus servir : un code de l'application déjà utilisé entre-temps, un code de secours effacé, déjà utilisé, ou d'un autre
    // compte. Rien n'est alors préparé. L'enregistrement refusera tout si une autre requête se sert du même code au même
    // instant : le compte et le code de secours sont contrôlés à l'écriture.
    public async Task<bool> TryPrepareCodeUseAsync(
        User account,
        Guid? backupCodeId,
        long? authenticatorStep,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        if (authenticatorStep is long step && !account.CanUseAuthenticatorStep(step))
        {
            return false;
        }

        BackupCode? backupCode = null;
        if (backupCodeId is Guid id)
        {
            backupCode = await twoFactorRepository.FindBackupCodeAsync(id, cancellationToken);
            if (backupCode == null || backupCode.UsedAt != null || backupCode.UserId != account.Id)
            {
                return false;
            }
        }

        if (authenticatorStep is long usedStep)
        {
            account.UseAuthenticatorStep(usedStep);
        }

        if (backupCode != null)
        {
            backupCode.MarkAsUsed(now);
            emailRequests.PrepareRequest(EmailRequest.ForBackupCodeUse(account.Id, now));
        }

        return true;
    }
}
