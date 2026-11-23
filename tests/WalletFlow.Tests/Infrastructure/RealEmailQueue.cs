using Microsoft.EntityFrameworkCore;
using WalletFlow.Application.Configuration;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Emails;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Persistence.Repositories;
using WalletFlow.Infrastructure.Persistence.Waiting;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Infrastructure.LocalTestDatabase;

namespace WalletFlow.Tests.Infrastructure;

// Fait passer la vraie file d'e-mails dans les tests de la vraie chaîne, comme la tâche de fond, avec les vrais textes et les
// vrais liens : seul l'envoi est remplacé. Donne aussi la vraie inscription, dont l'e-mail passe par cette file.
public static class RealEmailQueue
{
    // Crée le service qui envoie les e-mails de la file, sur cet accès à la base.
    public static EmailRequestProcessingService CreateProcessingService(
        WalletFlowDatabaseContext databaseContext,
        IEmailSender emailSender,
        ISecureTokenGenerator tokenGenerator,
        TimeProvider clock)
    {
        var accountRepository = new UserAccountRepository(databaseContext);
        var websiteSettings = new PublicWebsiteSettings("https://walletflow.test");
        var changeEmails = new FrenchAccountChangeEmails();

        return new EmailRequestProcessingService(
            new EmailRequestRepository(databaseContext, new EmailRequestWakeUp()),
            new EntityFrameworkDatabaseUnitOfWork(databaseContext),
            CreateSecurityJournal(databaseContext, clock),
            emailSender,
            new LinkEmailPreparation(
                accountRepository, tokenGenerator, new FrenchAccountRegistrationEmails(), new FrenchAccountRecoveryEmails(), changeEmails,
                websiteSettings, clock),
            new NoticeEmailPreparation(accountRepository, new FrenchSecurityAlertEmails(), changeEmails, websiteSettings),
            new AlertAndSupportEmailPreparation(
                accountRepository,
                new AlertRepository(databaseContext),
                new FrenchAlertEmails(),
                new SupportRequestRepository(databaseContext),
                new FrenchSupportEmails(),
                websiteSettings),
            clock);
    }

    // Fait un essai pour chaque demande de ce compte, dans l'ordre de la file, puis oublie les objets gardés en mémoire.
    public static async Task SendEmailsOfAccountAsync(
        WalletFlowDatabaseContext databaseContext,
        Guid accountId,
        IEmailSender emailSender,
        ISecureTokenGenerator tokenGenerator,
        TimeProvider clock)
    {
        var requestIds = await databaseContext.EmailRequests.AsNoTracking()
            .Where(request => request.UserId == accountId)
            .OrderBy(request => request.NextTryAt)
            .Select(request => request.Id)
            .ToListAsync();

        foreach (var requestId in requestIds)
        {
            await CreateProcessingService(databaseContext, emailSender, tokenGenerator, clock).ProcessAsync(requestId);
            databaseContext.ChangeTracker.Clear();
        }
    }

    // Inscrit un visiteur comme le ferait une requête, puis fait passer la file pour son compte, comme la tâche de fond.
    // Renvoie le résultat de l'inscription et l'identifiant du compte de l'adresse, s'il y en a un.
    public static async Task<(AccountRegistrationResult Result, Guid? AccountId)> RegisterThenSendEmailAsync(
        WalletFlowDatabaseContext databaseContext,
        RegistrationAttempt attempt,
        IPasswordHasher passwordHasher,
        IEmailSender emailSender,
        ISecureTokenGenerator tokenGenerator,
        TimeProvider clock)
    {
        var registrationService = new AccountRegistrationService(
            new UserAccountRepository(databaseContext),
            new EmailRequestRepository(databaseContext, new EmailRequestWakeUp()),
            CreateSavingService(databaseContext),
            new NewPasswordPolicy(passwordHasher, new FakeBreachedPasswordChecker()),
            new DatabaseAttemptCounter(databaseContext, clock),
            clock);

        var result = await registrationService.RegisterAsync(attempt);
        databaseContext.ChangeTracker.Clear();

        var email = EmailAddressRules.Normalize(attempt.EmailAddress);
        var accountId = await databaseContext.Users.AsNoTracking()
            .Where(user => user.Email == email)
            .Select(user => (Guid?)user.Id)
            .SingleOrDefaultAsync();

        if (accountId is Guid id)
        {
            await SendEmailsOfAccountAsync(databaseContext, id, emailSender, tokenGenerator, clock);
        }

        return (result, accountId);
    }
}
