using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.UserAccounts;

namespace WalletFlow.Application.AccountSettings;

// Cas d'utilisation : l'utilisateur connecté lit les informations de son compte (GR Compte). La double authentification se lit
// chez Keycloak, qui la gère.
public class ProfileService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IKeycloakAccounts keycloakAccounts;

    // Reçoit l'accès aux comptes et les comptes de Keycloak.
    public ProfileService(IUserAccountRepository accountRepository, IKeycloakAccounts keycloakAccounts)
    {
        this.accountRepository = accountRepository;
        this.keycloakAccounts = keycloakAccounts;
    }

    // Donne le profil du compte, ou null s'il n'existe plus. Ni le mot de passe ni aucun secret n'en font partie.
    public async Task<AccountProfile?> FindAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null)
        {
            return null;
        }

        return new AccountProfile
        {
            Email = account.Email,
            LastName = account.LastName,
            FirstName = account.FirstName,
            IsTwoFactorEnabled = await FindKeycloakTwoFactorAsync(account.KeycloakSubject, cancellationToken)
        };
    }

    // Lit chez Keycloak si la double authentification est activée. Renvoie null si Keycloak ne répond pas, ou ne connaît plus le
    // compte : le profil reste lisible, et l'application dit qu'elle ne sait pas.
    private async Task<bool?> FindKeycloakTwoFactorAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        try
        {
            return (await keycloakAccounts.FindAsync(keycloakSubject, cancellationToken))?.IsTwoFactorEnabled;
        }
        catch (KeycloakUnavailableException)
        {
            return null;
        }
    }
}
