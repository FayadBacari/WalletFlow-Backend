namespace WalletFlow.Application.AccountSettings;

// Ce que la vérification de l'identité a donné, avant une action sensible.
public sealed class AccountIdentityCheckResult
{
    // L'identité vérifiée, ou null si le mot de passe ou le code est faux, ou si le compte a fait ses vérifications de l'heure.
    public CheckedIdentity? Identity { get; init; }

    // Vrai si le compte a déjà fait ses vérifications du mot de passe de l'heure : rien n'a été vérifié (voir SessionPasswordCheck).
    public bool IsLimitReached { get; init; }

    // Vrai si le compte a activé la double authentification : un refus ne dit alors pas si c'est le mot de passe ou le code.
    public bool IsTwoFactorEnabled { get; init; }
}
