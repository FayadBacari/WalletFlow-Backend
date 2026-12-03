using System.Net;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;

namespace WalletFlow.Application.Administration;

// Cas d'utilisation : l'administrateur efface un compte Keycloak qui ne s'est jamais connecté à l'application (GR Admin), par
// exemple à la demande de la personne, écrite au support. Un compte qui a un profil ne s'efface pas d'ici : seule sa propre
// demande de suppression l'efface, avec ses 30 jours pour changer d'avis (GR Suppression). L'effacement est noté au journal.
public class AdminSignupDeletionService
{
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly IUserAccountRepository accountRepository;
    private readonly SecurityJournalService securityJournal;

    // Reçoit les comptes de Keycloak, l'accès aux profils et le journal de sécurité.
    public AdminSignupDeletionService(IKeycloakAccounts keycloakAccounts, IUserAccountRepository accountRepository, SecurityJournalService securityJournal)
    {
        this.keycloakAccounts = keycloakAccounts;
        this.accountRepository = accountRepository;
        this.securityJournal = securityJournal;
    }

    // Efface le compte chez Keycloak s'il existe et n'a toujours pas de profil. Le journal note l'action sans compte visé : il n'y
    // a pas de profil à viser. Une panne de Keycloak lève KeycloakUnavailableException, sans rien effacer ni noter. Un profil créé
    // dans l'instant entre la vérification et l'effacement perd son compte : la tâche de nuit efface alors ce profil.
    public async Task<AdminSignupDeletionResult> DeleteAsync(Guid administratorId, Guid keycloakId, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        if (await keycloakAccounts.FindAsync(keycloakId, cancellationToken) == null)
        {
            return new AdminSignupDeletionResult.NotFound();
        }

        if (await accountRepository.FindByKeycloakSubjectAsync(keycloakId, cancellationToken) != null)
        {
            return new AdminSignupDeletionResult.HasProfile();
        }

        await keycloakAccounts.DeleteAsync(keycloakId, cancellationToken);
        await securityJournal.SaveAdminActionNowAsync(administratorId, null, ipAddress);

        return new AdminSignupDeletionResult.Deleted();
    }
}
