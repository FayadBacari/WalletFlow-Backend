using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Administration;

// Cas d'utilisation : vérifie, à chaque requête d'administration, que l'utilisateur du jeton est administrateur et qu'il a
// activé la double authentification chez Keycloak (GR Admin, SS §4 et §8). Le rôle est relu en base à chaque fois : un rôle
// retiré par fn_changer_role ne sert plus dès la requête suivante, même avec un jeton déjà donné.
//
// Keycloak demande le code à chaque connexion par mot de passe dès que la double authentification est activée, et une passkey est
// déjà une preuve forte : une connexion plus récente que l'activation s'est donc faite avec l'un ou l'autre. Une connexion plus
// ancienne, elle, a pu se faire avec le mot de passe seul, par exemple une session ouverte sur un autre appareil avant
// l'activation : elle est refusée (décision du 4 décembre 2026, au lieu de l'« acr » des jetons).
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

    // Dit si l'utilisateur peut utiliser l'administration avec une connexion à Keycloak faite à ce moment (« auth_time » du jeton).
    // Un compte qui n'existe plus n'est pas administrateur.
    public async Task<AdministratorAccess> CheckAsync(Guid userId, DateTime keycloakLoginAt, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null || account.Role != UserRole.Administrator)
        {
            return AdministratorAccess.NotAdministrator;
        }

        // Le rôle reste en base, donné depuis le serveur (GR Admin) ; la double authentification se lit chez Keycloak.
        var state = await keycloakAccounts.FindAsync(account.KeycloakSubject, cancellationToken);
        if (state?.IsTwoFactorEnabled != true || state.TwoFactorEnabledAt is not DateTime enabledAt)
        {
            return AdministratorAccess.TwoFactorRequired;
        }

        // « auth_time » compte en secondes entières, la date de Keycloak en millisecondes : seule la seconde de l'activation compte.
        if (keycloakLoginAt < enabledAt.AddTicks(-(enabledAt.Ticks % TimeSpan.TicksPerSecond)))
        {
            return AdministratorAccess.LoginBeforeTwoFactor;
        }

        return AdministratorAccess.Granted;
    }
}
