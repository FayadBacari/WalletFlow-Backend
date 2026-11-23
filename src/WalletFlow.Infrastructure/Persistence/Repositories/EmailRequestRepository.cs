using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Emails;
using WalletFlow.Domain.NotificationsAndSupport;

namespace WalletFlow.Infrastructure.Persistence.Repositories;

// Accès à la file d'e-mails, avec EF Core. Une demande qui entre dans la file réveille la tâche de fond des e-mails,
// mais seulement une fois enregistrée : la tâche ne cherche donc jamais une demande qui n'est pas encore en base.
public class EmailRequestRepository : IEmailRequestRepository
{
    private readonly WalletFlowDatabaseContext databaseContext;
    private readonly EmailRequestWakeUp wakeUp;
    private bool savesNewRequests = false;

    // Reçoit l'accès à la base de la requête en cours, et le réveil de la tâche de fond.
    public EmailRequestRepository(WalletFlowDatabaseContext databaseContext, EmailRequestWakeUp wakeUp)
    {
        this.databaseContext = databaseContext;
        this.wakeUp = wakeUp;

        databaseContext.SavingChanges += NoteNewRequests;
        databaseContext.SavedChanges += WakeUpAfterSaving;
    }

    // Prépare l'entrée d'une demande dans la file.
    public void PrepareRequest(EmailRequest request)
    {
        databaseContext.EmailRequests.Add(request);
    }

    // Donne la prochaine demande à essayer : celles de sécurité d'abord, puis les alertes et les réponses du support, chaque groupe
    // par ancienneté. La file reste courte : le tri porte sur les seules demandes dont l'heure est passée (index ix_demande_email_essai).
    public async Task<Guid?> FindNextDueIdAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        return await databaseContext.EmailRequests
            .Where(request => request.NextTryAt <= now)
            .OrderBy(request => request.Type == EmailRequestType.Alert || request.Type == EmailRequestType.SupportResponse)
            .ThenBy(request => request.NextTryAt)
            .Select(request => (Guid?)request.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    // Cherche une demande par son identifiant. La demande lue est suivie.
    public async Task<EmailRequest?> FindAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        return await databaseContext.EmailRequests.SingleOrDefaultAsync(request => request.Id == requestId, cancellationToken);
    }

    // Prépare la sortie d'une demande de la file.
    public void PrepareRemoval(EmailRequest request)
    {
        databaseContext.EmailRequests.Remove(request);
    }

    // Prépare la sortie des liens d'inscription qui attendent pour ce compte. EF Core suit ces demandes : si la tâche de fond
    // vient d'en sortir une, son effacement ne trouve plus la ligne, et l'enregistrement échoue.
    public async Task PrepareWaitingSignupLinksRemovalAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var waitingLinks = await databaseContext.EmailRequests
            .Where(request => request.UserId == userId && request.Type == EmailRequestType.SignupConfirmationLink)
            .ToListAsync(cancellationToken);

        databaseContext.EmailRequests.RemoveRange(waitingLinks);
    }

    // Juste avant un enregistrement : note s'il fait entrer des demandes dans la file.
    private void NoteNewRequests(object? sender, SavingChangesEventArgs eventArgs)
    {
        savesNewRequests = databaseContext.ChangeTracker.Entries<EmailRequest>()
            .Any(entry => entry.State == EntityState.Added);
    }

    // Juste après un enregistrement réussi : réveille la tâche de fond si des demandes viennent d'entrer dans la file.
    private void WakeUpAfterSaving(object? sender, SavedChangesEventArgs eventArgs)
    {
        if (savesNewRequests)
        {
            savesNewRequests = false;
            wakeUp.Signal();
        }
    }
}
