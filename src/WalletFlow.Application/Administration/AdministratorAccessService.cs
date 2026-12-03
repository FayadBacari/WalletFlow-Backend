using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Administration;

// Cas d'utilisation : vérifie, à chaque requête d'administration, que l'utilisateur du jeton est administrateur et qu'il a
// activé la double authentification chez Keycloak (GR Admin, SS §4 et §8). Le rôle est relu en base à chaque fois : un rôle
// retiré par fn_changer_role ne sert plus dès la requête suivante, même avec un jeton déjà donné.
public class AdministratorAccessService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IKeycloakAccounts keycloakAccounts;

    // Reçoit l'accès aux comptes.
    public AdministratorAccessService(IUserAccountRepository accountRepository, IKeycloakAccounts keycloakAccounts)
    {
        this.accountRepository = accountRepository;
        this.keycloakAccounts = keycloakAccounts;
    }

    // Dit si l'utilisateur peut utiliser l'administration. Un compte qui n'existe plus n'est pas administrateur.
    public async Task<AdministratorAccess> CheckAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null || account.Role != UserRole.Administrator)
        {
            return AdministratorAccess.NotAdministrator;
        }

        // Le rôle reste en base, donné depuis le serveur (GR Admin) ; la double authentification se lit chez Keycloak.
        if ((await keycloakAccounts.FindAsync(account.KeycloakSubject, cancellationToken))?.IsTwoFactorEnabled != true)
        {
            return AdministratorAccess.TwoFactorRequired;
        }

        return AdministratorAccess.Granted;
    }
}
