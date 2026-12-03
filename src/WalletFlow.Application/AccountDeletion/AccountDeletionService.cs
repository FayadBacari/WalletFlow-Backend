using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.AccountDeletion;

// Cas d'utilisation : l'utilisateur connecté demande la suppression de son compte (GR Suppression, SS §2 et §7). C'est une
// action sensible : la personne vient de se reconnecter chez Keycloak, il y a moins de 5 minutes, avec son mot de passe et un code
// si la double authentification est activée, ou une passkey (GR Compte). En une seule transaction, la demande annule les liens
// en attente du compte et confirme la demande par e-mail ; puis les sessions Keycloak du compte se ferment, et l'autorisation de
// chaque banque est révoquée chez le prestataire. Le compte sera effacé 30 jours après, sauf si l'utilisateur se reconnecte
// avant. Chaque demande est notée au journal (SS §11).
public class AccountDeletionService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IEmailRequestRepository emailRequests;
    private readonly DatabaseChangesSavingService savingService;
    private readonly SecurityJournalService securityJournal;
    private readonly AccountDeletionFollowUp followUp;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la demande a besoin.
    public AccountDeletionService(
        IUserAccountRepository accountRepository,
        IEmailRequestRepository emailRequests,
        DatabaseChangesSavingService savingService,
        SecurityJournalService securityJournal,
        AccountDeletionFollowUp followUp,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.emailRequests = emailRequests;
        this.savingService = savingService;
        this.securityJournal = securityJournal;
        this.followUp = followUp;
        this.clock = clock;
    }

    // Vérifie que la connexion est récente, enregistre la demande, puis ferme les sessions Keycloak et révoque les banques. Une
    // révocation que le prestataire ne confirme pas ne bloque pas la demande : la tâche de fond la réessaiera.
    public async Task<AccountDeletionResult> RequestAsync(AccountDeletionAttempt attempt, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(attempt.UserId, cancellationToken);
        if (account == null)
        {
            return new AccountDeletionResult.AccountGone();
        }

        if (!RecentLoginRules.IsRecent(attempt.KeycloakLoginAt, clock.GetUtcNow().UtcDateTime))
        {
            return new AccountDeletionResult.ReauthenticationRequired();
        }

        var erasesAt = await savingService.SaveWithRetriesAsync<DateTime?>(() => PrepareDeletionAsync(attempt, cancellationToken), null, cancellationToken);
        if (erasesAt == null)
        {
            return new AccountDeletionResult.AccountGone();
        }

        var areSessionsClosed = await followUp.CloseAccessesAsync(account, attempt.IpAddress, cancellationToken);

        return new AccountDeletionResult.Requested { ErasesAt = erasesAt.Value, AreKeycloakSessionsLeftOpen = !areSessionsClosed };
    }

    // Un passage : relit le compte. Une demande déjà enregistrée par une autre requête n'est pas refaite : sa date d'effacement
    // est rendue telle quelle. Sinon, prépare la demande, l'effacement des liens, l'e-mail de confirmation et l'événement du
    // journal. Le compte est contrôlé à l'enregistrement : une connexion qui annule au même instant fait recommencer le passage.
    // Donne null si le compte n'existe plus.
    private async Task<PreparedChanges<DateTime?>> PrepareDeletionAsync(AccountDeletionAttempt attempt, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(attempt.UserId, cancellationToken);
        if (account == null)
        {
            return PreparedChanges<DateTime?>.NothingToSave(null);
        }

        if (account.DeletionRequestedAt is DateTime alreadyRequestedAt)
        {
            return PreparedChanges<DateTime?>.NothingToSave(AccountDeletionRules.FindErasureMoment(alreadyRequestedAt));
        }

        var now = clock.GetUtcNow().UtcDateTime;
        account.RequestDeletion(now);
        accountRepository.PrepareUnchangedCheck(account);
        await accountRepository.PrepareAllLinksRemovalAsync(account.Id, cancellationToken);
        emailRequests.PrepareRequest(EmailRequest.ForDeletionRequest(account.Id, now));
        securityJournal.PrepareEvent(SecurityEventType.DeletionRequest, SecurityEventResult.Success, account.Id, attempt.IpAddress);

        return PreparedChanges<DateTime?>.SaveThenReturn(AccountDeletionRules.FindErasureMoment(now));
    }
}
