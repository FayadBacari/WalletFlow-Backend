using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Application.UserAccounts;

// Cas d'utilisation : efface chez Keycloak les inscriptions non confirmées une fois leur lien expiré (GR Auth). On ne garde pas
// l'adresse d'une personne qui ne s'est peut-être jamais inscrite.
public class UnconfirmedAccountsCleanupService
{
    // Une inscription Keycloak non confirmée est effacée 24 heures après, plus une heure de marge : son premier lien a expiré.
    public static readonly TimeSpan KeycloakSignupLifetime = TimeSpan.FromHours(25);

    // Au plus 500 inscriptions Keycloak par passage : le suivant reprendra la suite.
    public const int MaximumKeycloakSignupsPerPass = 500;

    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly TimeProvider clock;

    // Reçoit les comptes de Keycloak et l'horloge.
    public UnconfirmedAccountsCleanupService(
        IKeycloakAccounts keycloakAccounts,
        TimeProvider clock)
    {
        this.keycloakAccounts = keycloakAccounts;
        this.clock = clock;
    }

    // Efface chez Keycloak les inscriptions non confirmées depuis plus de 25 heures, et renvoie leur nombre. Chacune est relue juste
    // avant son effacement : une adresse confirmée entre la liste et l'effacement garde son compte. Une panne de Keycloak lève
    // KeycloakUnavailableException : les inscriptions déjà effacées le restent, et le passage suivant reprend la suite.
    public async Task<int> DeleteExpiredKeycloakSignupsAsync(CancellationToken cancellationToken = default)
    {
        var limit = clock.GetUtcNow().UtcDateTime - KeycloakSignupLifetime;
        var subjects = await keycloakAccounts.FindUnconfirmedCreatedBeforeAsync(limit, MaximumKeycloakSignupsPerPass, cancellationToken);
        var deletedCount = 0;

        foreach (var subject in subjects)
        {
            var account = await keycloakAccounts.FindAsync(subject, cancellationToken);
            if (account == null || account.IsEmailConfirmed || account.CreatedAt >= limit)
            {
                continue;
            }

            await keycloakAccounts.DeleteAsync(subject, cancellationToken);
            deletedCount = deletedCount + 1;
        }

        return deletedCount;
    }
}
