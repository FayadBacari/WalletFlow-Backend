using WalletFlow.Application.Emails;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.AccountDeletion;

// Cas d'utilisation de la tâche de fond : efface définitivement les comptes dont la suppression est demandée depuis 30 jours
// (GR Suppression, SS §7). Chaque effacement a sa propre transaction, avec l'e-mail qui le confirme : il garde l'adresse du
// compte jusqu'à son envoi. La base efface tout ce qui appartient au compte, et le journal garde ses événements sans lui.
// Un compte Keycloak perd d'abord son identité chez Keycloak : la base garde son identifiant Keycloak jusqu'au succès de cet
// appel (stratégie §5.6). Si Keycloak ne répond pas, rien n'est effacé, et le passage suivant de la tâche réessaie.
public class AccountErasureService
{
    // Un compte Keycloak n'est effacé qu'une minute après ses 30 jours : une requête commencée juste avant l'échéance, qui annule
    // la demande, a fini de l'enregistrer avant que son identité Keycloak disparaisse.
    public static readonly TimeSpan KeycloakMargin = TimeSpan.FromMinutes(1);

    private readonly IUserAccountRepository accountRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly DatabaseChangesSavingService savingService;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux comptes, la file d'e-mails, l'enregistrement, les comptes de Keycloak et l'horloge.
    public AccountErasureService(
        IUserAccountRepository accountRepository,
        IEmailRequestRepository emailRequests,
        DatabaseChangesSavingService savingService,
        IKeycloakAccounts keycloakAccounts,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.emailRequests = emailRequests;
        this.savingService = savingService;
        this.keycloakAccounts = keycloakAccounts;
        this.clock = clock;
    }

    // Donne les comptes dont la suppression est demandée depuis 30 jours ou plus.
    public async Task<List<Guid>> FindAccountsToEraseAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        return await accountRepository.FindAccountsToEraseAsync(now - AccountDeletionRules.ErasureDelay, cancellationToken);
    }

    // Efface ce compte, avec l'e-mail qui le confirme, si sa suppression est toujours demandée depuis 30 jours. Renvoie faux si
    // le compte n'est plus à effacer : une connexion a annulé la demande, ou il est déjà effacé ; ou, pour un compte Keycloak, si
    // la minute de marge n'est pas passée : le passage suivant de la tâche l'efface.
    public async Task<bool> EraseAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);
        if (account == null || !account.IsDueForErasureAt(now))
        {
            return false;
        }

        if (!account.IsDueForErasureAt(now - KeycloakMargin))
        {
            return false;
        }

        await keycloakAccounts.DeleteAsync(account.KeycloakSubject, cancellationToken);

        return await savingService.SaveWithRetriesAsync(() => PrepareErasureAsync(userId, cancellationToken), false, cancellationToken);
    }

    // Efface tout de suite ce profil dont le compte Keycloak n'existe plus : personne ne peut plus s'y connecter, et ses données
    // n'ont plus de propriétaire. Le compte est relu chez Keycloak juste avant : seule la réponse « inconnu » pour ce compte précis
    // efface, jamais son absence d'une liste. Renvoie faux si Keycloak connaît encore le compte, ou si le profil a disparu ou
    // changé de compte entre-temps. Une panne de Keycloak lève KeycloakUnavailableException, sans rien effacer.
    public async Task<bool> EraseOrphanAsync(Guid userId, Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        if (await keycloakAccounts.FindAsync(keycloakSubject, cancellationToken) != null)
        {
            return false;
        }

        return await savingService.SaveWithRetriesAsync(
            async () =>
            {
                var account = await accountRepository.FindByIdAsync(userId, cancellationToken);
                if (account == null || account.KeycloakSubject != keycloakSubject)
                {
                    return PreparedChanges<bool>.NothingToSave(false);
                }

                accountRepository.PrepareErasure(account);
                emailRequests.PrepareRequest(EmailRequest.ForAccountErasure(account.Email, clock.GetUtcNow().UtcDateTime));

                return PreparedChanges<bool>.SaveThenReturn(true);
            },
            false,
            cancellationToken);
    }

    // Un passage : relit le compte, vérifie que son effacement est dû, puis le prépare avec l'e-mail. Le compte est effacé en
    // vérifiant sa version : une connexion qui annule la demande au même instant fait recommencer le passage, qui ne trouve
    // alors plus rien à effacer.
    private async Task<PreparedChanges<bool>> PrepareErasureAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);

        if (account == null || !account.IsDueForErasureAt(now))
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        accountRepository.PrepareErasure(account);
        emailRequests.PrepareRequest(EmailRequest.ForAccountErasure(account.Email, now));

        return PreparedChanges<bool>.SaveThenReturn(true);
    }
}
