using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Application.Administration;

// Cas d'utilisation : l'administrateur voit des statistiques globales et anonymes (GR Admin) : les comptes par état, les
// inscriptions Keycloak non confirmées, les blocages des 30 derniers jours chez Keycloak, les connexions bancaires actives et
// les demandes de support par état. Aucun chiffre ne porte sur l'argent.
public class AdminStatisticsService
{
    // Les blocages se comptent sur les 30 derniers jours (GR Admin).
    public static readonly TimeSpan LockoutPeriod = TimeSpan.FromDays(30);

    private readonly IAdministrationRepository administrationRepository;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly TimeProvider clock;

    // Reçoit l'accès de l'administrateur, les comptes de Keycloak et l'horloge qui dit d'où partent les 30 derniers jours.
    public AdminStatisticsService(
        IAdministrationRepository administrationRepository,
        IKeycloakAccounts keycloakAccounts,
        TimeProvider clock)
    {
        this.administrationRepository = administrationRepository;
        this.keycloakAccounts = keycloakAccounts;
        this.clock = clock;
    }

    // Compte tout, à ce moment.
    public async Task<AdministrationStatistics> ReadAsync(CancellationToken cancellationToken = default)
    {
        var statistics = await administrationRepository.CountStatisticsAsync(cancellationToken);

        // Les inscriptions non confirmées sont celles de Keycloak, qui n'ont pas encore de profil (GR Admin).
        var keycloakSignups = await keycloakAccounts.CountUnconfirmedAsync(cancellationToken);

        // Les blocages sont les événements de Keycloak (GR Auth).
        var since = clock.GetUtcNow().UtcDateTime - LockoutPeriod;
        var keycloakLockouts = await keycloakAccounts.CountLockoutsSinceAsync(since, cancellationToken);

        return statistics with
        {
            NotConfirmedAccounts = keycloakSignups,
            RecentLockouts = keycloakLockouts
        };
    }
}
