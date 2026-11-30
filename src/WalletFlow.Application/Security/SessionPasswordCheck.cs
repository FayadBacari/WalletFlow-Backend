using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Security;

// Vérifie un mot de passe redemandé dans une session, avant une action sensible : changement du mot de passe ou de l'adresse,
// activation ou désactivation de la double authentification, suppression, téléchargement des données (GR Compte, SS §2). Ces
// mots de passe ne comptent pas pour le blocage du compte (SS §2) : une session volée pourrait sinon bloquer son propriétaire.
// Ils ont donc leur propre plafond, 10 vérifications par heure et par compte, toutes ces actions ensemble (SS §6), compté avant
// le calcul Argon2id, même depuis plusieurs adresses IP.
public class SessionPasswordCheck
{
    private readonly IPasswordHasher passwordHasher;
    private readonly IAttemptCounter attemptCounter;

    // Reçoit le hachage des mots de passe et le compteur des limites.
    public SessionPasswordCheck(IPasswordHasher passwordHasher, IAttemptCounter attemptCounter)
    {
        this.passwordHasher = passwordHasher;
        this.attemptCounter = attemptCounter;
    }

    // Compte la vérification, puis compare le mot de passe tapé à l'empreinte du compte. La vérification compte même si le client
    // raccroche : il ne peut pas dépasser le plafond en abandonnant ses requêtes.
    public async Task<SessionPasswordCheckOutcome> CheckAsync(Guid accountId, string password, string passwordHash, CancellationToken cancellationToken = default)
    {
        var count = await attemptCounter.TryCountAsync(AttemptLimits.PasswordCheckPerAccount, accountId.ToString(), CancellationToken.None);

        if (!count.IsAccepted)
        {
            return SessionPasswordCheckOutcome.TooManyChecks;
        }

        return await passwordHasher.VerifyAsync(PasswordRules.Normalize(password), passwordHash, cancellationToken)
            ? SessionPasswordCheckOutcome.Right
            : SessionPasswordCheckOutcome.Wrong;
    }
}

// Ce que la vérification d'un mot de passe redemandé a donné.
public enum SessionPasswordCheckOutcome
{
    // Le mot de passe est le bon.
    Right,

    // Le mot de passe est faux.
    Wrong,

    // Le compte a déjà fait ses 10 vérifications de l'heure : le mot de passe n'a pas été vérifié.
    TooManyChecks
}
