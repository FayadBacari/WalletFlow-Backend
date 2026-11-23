namespace WalletFlow.Application.TwoFactorAuthentication;

// Une connexion dont le mot de passe est bon, et qui attend son code. Aucune session n'est encore ouverte (SS §2).
// L'empreinte du mot de passe vérifié dit si le mot de passe a changé pendant l'attente (voir PasswordHashFingerprint).
public class WaitingLogin
{
    public required Guid AccountId { get; init; }
    public required string PasswordFingerprint { get; init; }
    public required int TriedCodeCount { get; init; }
}
