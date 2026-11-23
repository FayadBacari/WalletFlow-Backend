using System.Net;
using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Emails;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Persistence.Repositories;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie la file d'e-mails sur la vraie base (DD §9.4, SS §9). Chaque test annule sa transaction à la fin : la base reste vide.
// Les dates de ces tests sont en 2001 : une demande validée par un autre test, toujours plus récente, n'est jamais à leur heure.
public class EmailRequestRepositoryTests
{
    private static readonly DateTime Now = new DateTime(2001, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly IPAddress IpAddress = IPAddress.Parse("2001:db8::7");

    // Fait entrer ces demandes dans la vraie file, comme un service, puis oublie les objets gardés en mémoire.
    private static async Task SaveAsync(WalletFlowDatabaseContext databaseContext, EmailRequestRepository repository, params EmailRequest[] requests)
    {
        foreach (var request in requests)
        {
            repository.PrepareRequest(request);
        }

        Assert.True(await TrySaveChangesAsync(databaseContext));
        databaseContext.ChangeTracker.Clear();
    }

    // Lit le code enregistré pour le type de cette demande.
    private static async Task<string> ReadTypeCodeAsync(WalletFlowDatabaseContext databaseContext, Guid requestId)
    {
        return await databaseContext.Database
            .SqlQuery<string>($"SELECT type_demande_email AS \"Value\" FROM demande_email WHERE id_demande_email = {requestId}")
            .SingleAsync();
    }

    // Chaque type d'e-mail a le code du dictionnaire de données, et chaque valeur revient telle quelle.
    [Fact]
    public async Task EachRequestIsSavedWithItsDatabaseCodeAndReadBackUnchanged()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, "file-codes@exemple.test");
        var repository = new EmailRequestRepository(databaseContext, new EmailRequestWakeUp());
        var requestsAndCodes = new List<(EmailRequest Request, string Code)>
        {
            (EmailRequest.ForPasswordRecovery("file-codes@exemple.test", IpAddress, Now), "recuperation_mdp"),
            (EmailRequest.ForAccountUnlock(account.Id, Now), "deblocage"),
            (EmailRequest.ForEmailChange(account.Id, "nouvelle-file@exemple.test", Now), "changement_email"),
            (EmailRequest.ForEmailChangedNotice(account.Id, "ancienne-file@exemple.test", Now), "avis_ancienne_adresse"),
            (EmailRequest.ForNewDevice(account.Id, Now), "nouvel_appareil"),
            (EmailRequest.ForPasswordChange(account.Id, Now), "changement_mdp"),
            (EmailRequest.ForSignupConfirmationLink(account.Id, Now), "lien_inscription"),
            (EmailRequest.ForSignupAttemptNotice(account.Id, Now), "avis_inscription")
        };

        await SaveAsync(databaseContext, repository, requestsAndCodes.Select(pair => pair.Request).ToArray());

        foreach (var (request, code) in requestsAndCodes)
        {
            Assert.Equal(code, await ReadTypeCodeAsync(databaseContext, request.Id));

            var savedRequest = await repository.FindAsync(request.Id);
            Assert.NotNull(savedRequest);
            Assert.Equal(request.Type, savedRequest.Type);
            Assert.Equal(request.EmailAddress, savedRequest.EmailAddress);
            Assert.Equal(request.IpAddress, savedRequest.IpAddress);
            Assert.Equal(request.UserId, savedRequest.UserId);
            Assert.Equal(Now, savedRequest.RequestedAt);
            Assert.Equal(Now, savedRequest.NextTryAt);
            Assert.Equal(0, savedRequest.FailedTryCount);
            Assert.Null(savedRequest.AlertId);
        }
    }

    // L'essai le plus en retard passe en premier. Une demande dont l'heure est exactement maintenant est déjà due,
    // et une demande prévue une microseconde plus tard attend.
    [Fact]
    public async Task NextDueRequestIsTheOneWaitingTheLongest()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, "file-ordre@exemple.test");
        var repository = new EmailRequestRepository(databaseContext, new EmailRequestWakeUp());
        var later = EmailRequest.ForNewDevice(account.Id, Now.AddTicks(10));
        var exactlyNow = EmailRequest.ForNewDevice(account.Id, Now);
        var oldest = EmailRequest.ForNewDevice(account.Id, Now.AddMinutes(-1));
        await SaveAsync(databaseContext, repository, later, exactlyNow, oldest);

        Assert.Equal(oldest.Id, await repository.FindNextDueIdAsync(Now));

        repository.PrepareRemoval(Assert.IsType<EmailRequest>(await repository.FindAsync(oldest.Id)));
        Assert.True(await TrySaveChangesAsync(databaseContext));
        Assert.Equal(exactlyNow.Id, await repository.FindNextDueIdAsync(Now));

        repository.PrepareRemoval(Assert.IsType<EmailRequest>(await repository.FindAsync(exactlyNow.Id)));
        Assert.True(await TrySaveChangesAsync(databaseContext));
        Assert.Null(await repository.FindNextDueIdAsync(Now));
        Assert.Equal(later.Id, await repository.FindNextDueIdAsync(Now.AddTicks(10)));
    }

    // SS §9 : un lien ou une alerte de sécurité passe avant les alertes et les réponses du support, même plus anciennes : une vague
    // d'alertes ne retarde jamais un lien de récupération.
    [Fact]
    public async Task SecurityEmailPassesBeforeAnOlderAlert()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, "file-priorite@exemple.test");
        var repository = new EmailRequestRepository(databaseContext, new EmailRequestWakeUp());
        var alert = Alert.ForSuggestions(account.Id, new DateOnly(2026, 10, 1), Now.AddHours(-1));
        databaseContext.Alerts.Add(alert);
        await databaseContext.SaveChangesAsync();
        databaseContext.ChangeTracker.Clear();
        var olderAlertEmail = EmailRequest.ForAlert(alert);
        var recovery = EmailRequest.ForPasswordRecovery("file-priorite@exemple.test", null, Now);
        await SaveAsync(databaseContext, repository, olderAlertEmail, recovery);

        Assert.Equal(recovery.Id, await repository.FindNextDueIdAsync(Now));

        repository.PrepareRemoval(Assert.IsType<EmailRequest>(await repository.FindAsync(recovery.Id)));
        Assert.True(await TrySaveChangesAsync(databaseContext));
        Assert.Equal(olderAlertEmail.Id, await repository.FindNextDueIdAsync(Now));
    }

    // Seul l'enregistrement réussi d'une nouvelle demande réveille la tâche de fond : ni un autre enregistrement,
    // ni un enregistrement que la base refuse. Une demande d'un autre type que la récupération vise toujours un compte.
    [Fact]
    public async Task OnlyASavedNewRequestWakesTheBackgroundTaskUp()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var wakeUp = new EmailRequestWakeUp();
        var repository = new EmailRequestRepository(databaseContext, wakeUp);
        var account = await SaveConfirmedAccountAsync(databaseContext, "file-reveil@exemple.test");
        Assert.False(await wakeUp.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        var request = EmailRequest.ForPasswordChange(account.Id, Now);
        await SaveAsync(databaseContext, repository, request);
        Assert.True(await wakeUp.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        var savedRequest = Assert.IsType<EmailRequest>(await repository.FindAsync(request.Id));
        Assert.True(savedRequest.RecordFailedTry(Now));
        Assert.True(await TrySaveChangesAsync(databaseContext));
        Assert.False(await wakeUp.WaitAsync(TimeSpan.Zero, CancellationToken.None));

        repository.PrepareRequest(new EmailRequest { Type = EmailRequestType.NewDevice, RequestedAt = Now, NextTryAt = Now });
        await Assert.ThrowsAsync<DbUpdateException>(() => TrySaveChangesAsync(databaseContext));
        Assert.False(await wakeUp.WaitAsync(TimeSpan.Zero, CancellationToken.None));
    }

    // Une nouvelle inscription sort de la file les liens d'inscription qui attendent pour ce compte, et seulement eux : l'avis,
    // les autres e-mails du compte et les liens d'un autre compte restent.
    [Fact]
    public async Task WaitingSignupLinksOfTheAccountAreTheOnlyOnesRemoved()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, "file-inscription@exemple.test");
        var otherAccount = await SaveConfirmedAccountAsync(databaseContext, "file-inscription-autre@exemple.test");
        var repository = new EmailRequestRepository(databaseContext, new EmailRequestWakeUp());
        var waitingLink = EmailRequest.ForSignupConfirmationLink(account.Id, Now);
        var notice = EmailRequest.ForSignupAttemptNotice(account.Id, Now);
        var newDevice = EmailRequest.ForNewDevice(account.Id, Now);
        var otherLink = EmailRequest.ForSignupConfirmationLink(otherAccount.Id, Now);
        await SaveAsync(databaseContext, repository, waitingLink, notice, newDevice, otherLink);

        await repository.PrepareWaitingSignupLinksRemovalAsync(account.Id);
        Assert.True(await TrySaveChangesAsync(databaseContext));
        databaseContext.ChangeTracker.Clear();

        var remaining = await databaseContext.EmailRequests.AsNoTracking()
            .Where(request => request.UserId == account.Id || request.UserId == otherAccount.Id)
            .Select(request => request.Id)
            .ToListAsync();
        Assert.Equal(new[] { notice.Id, newDevice.Id, otherLink.Id }.Order(), remaining.Order());
    }

    // Si la tâche de fond sort le lien de la file juste avant, l'effacement ne trouve plus la ligne : l'enregistrement échoue,
    // et le passage suivant relit la file.
    [Fact]
    public async Task LinkSentJustBeforeTheRemovalMakesTheSaveFail()
    {
        await using var databaseContext = CreateDatabaseContext();
        await using var transaction = await databaseContext.Database.BeginTransactionAsync();
        var account = await SaveConfirmedAccountAsync(databaseContext, "file-inscription-course@exemple.test");
        var repository = new EmailRequestRepository(databaseContext, new EmailRequestWakeUp());
        var waitingLink = EmailRequest.ForSignupConfirmationLink(account.Id, Now);
        await SaveAsync(databaseContext, repository, waitingLink);

        await repository.PrepareWaitingSignupLinksRemovalAsync(account.Id);
        await WriteAsAnotherRequestAsync(databaseContext, () =>
            databaseContext.Database.ExecuteSqlAsync($"DELETE FROM demande_email WHERE id_demande_email = {waitingLink.Id}"));

        Assert.False(await TrySaveChangesAsync(databaseContext));
    }
}
