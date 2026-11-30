using WalletFlow.Application.Security;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.UserAccounts;

// La règle d'un nouveau mot de passe, à l'inscription, au changement et à la récupération (GR Auth, SS §2) : ses règles de forme,
// puis les fuites de données connues, avant son hachage Argon2id. Le mot de passe reçu est toujours déjà normalisé (voir
// PasswordRules.Normalize).
public class NewPasswordPolicy
{
    private readonly IPasswordHasher passwordHasher;
    private readonly IBreachedPasswordChecker breachedPasswordChecker;

    // Reçoit le hachage des mots de passe et la recherche des fuites connues.
    public NewPasswordPolicy(IPasswordHasher passwordHasher, IBreachedPasswordChecker breachedPasswordChecker)
    {
        this.passwordHasher = passwordHasher;
        this.breachedPasswordChecker = breachedPasswordChecker;
    }

    // Donne la raison du refus de ce mot de passe, ou null s'il est accepté : ses règles d'abord, qui ne demandent aucun appel,
    // puis les fuites connues.
    public async Task<NewPasswordRefusal?> FindRefusalAsync(string normalizedPassword, CancellationToken cancellationToken = default)
    {
        if (!PasswordRules.IsValid(normalizedPassword))
        {
            return NewPasswordRefusal.BreaksRules;
        }

        if (await breachedPasswordChecker.IsBreachedAsync(normalizedPassword, cancellationToken))
        {
            return NewPasswordRefusal.Breached;
        }

        return null;
    }

    // Vrai si ce mot de passe figure dans une fuite de données connue.
    public async Task<bool> IsBreachedAsync(string normalizedPassword, CancellationToken cancellationToken = default)
    {
        return await breachedPasswordChecker.IsBreachedAsync(normalizedPassword, cancellationToken);
    }

    // Hache le mot de passe accepté.
    public async Task<string> HashAsync(string normalizedPassword, CancellationToken cancellationToken = default)
    {
        return await passwordHasher.HashAsync(normalizedPassword, cancellationToken);
    }
}

// Pourquoi un nouveau mot de passe est refusé.
public enum NewPasswordRefusal
{
    // Il ne suit pas les règles de forme : longueur, majuscule, minuscule, chiffre, caractère spécial, aucun caractère invisible.
    BreaksRules,

    // Il figure dans une fuite de données connue.
    Breached
}
