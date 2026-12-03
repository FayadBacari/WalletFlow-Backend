using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation de la tâche de fond : prévient l'utilisateur de chaque connexion faite avec un code de secours (GR
// Notifications, décision D7). Keycloak ne l'envoie pas lui-même, mais garde la connexion dans ses événements. Le profil garde la
// connexion la plus récente déjà signalée : deux passages qui lisent les mêmes événements, ou deux instances de l'API, ne
// l'envoient jamais deux fois.
public class BackupCodeAlertService
{
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly IUserAccountRepository accountRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly DatabaseChangesSavingService savingService;

    // Reçoit les comptes de Keycloak, l'accès aux profils, la file d'e-mails et l'enregistrement.
    public BackupCodeAlertService(
        IKeycloakAccounts keycloakAccounts,
        IUserAccountRepository accountRepository,
        IEmailRequestRepository emailRequests,
        DatabaseChangesSavingService savingService)
    {
        this.keycloakAccounts = keycloakAccounts;
        this.accountRepository = accountRepository;
        this.emailRequests = emailRequests;
        this.savingService = savingService;
    }

    // Lit les connexions par code de secours depuis cette date, et prépare l'alerte de chacune qui n'a pas encore été signalée.
    // Renvoie le nombre d'alertes. Une connexion d'un compte qui n'a pas encore de profil n'en envoie pas.
    public async Task<int> SendAlertsAsync(DateTime since, CancellationToken cancellationToken = default)
    {
        var alertCount = 0;

        foreach (var login in await keycloakAccounts.FindRecoveryCodeLoginsAsync(since, cancellationToken))
        {
            if (await SendAlertAsync(login, cancellationToken))
            {
                alertCount = alertCount + 1;
            }
        }

        return alertCount;
    }

    // Prépare l'alerte de cette connexion si elle est plus récente que la dernière signalée, avec la date qui la marque signalée,
    // dans la même transaction.
    private async Task<bool> SendAlertAsync(KeycloakRecoveryCodeLogin login, CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(
            async () =>
            {
                var profile = await accountRepository.FindByKeycloakSubjectAsync(login.Subject, cancellationToken);
                if (profile == null || !profile.RecordBackupCodeAlert(login.At))
                {
                    return PreparedChanges<bool>.NothingToSave(false);
                }

                emailRequests.PrepareRequest(EmailRequest.ForBackupCodeUse(profile.Id, login.At));
                return PreparedChanges<bool>.SaveThenReturn(true);
            },
            false,
            cancellationToken);
    }
}
