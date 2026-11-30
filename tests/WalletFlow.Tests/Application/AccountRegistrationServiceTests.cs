using WalletFlow.Application.Configuration;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Emails;
using WalletFlow.Tests.Fakes;
using WalletFlow.Application.Security;

namespace WalletFlow.Tests.Application;

// Vérifie le cas d'utilisation de l'inscription (GR Auth, SS §2), avec de faux outils. L'inscription met son e-mail dans la
// file : les tests qui lisent l'e-mail font d'abord passer la file, comme la tâche de fond.
public class AccountRegistrationServiceTests
{
    private const string TypedEmail = " Nouvel.Utilisateur@Exemple.test ";
    private const string Email = "nouvel.utilisateur@exemple.test";
    private const string ValidPassword = "Mot-De-Passe-Valide-1";
    private const string OldHash = "ancienne-empreinte-du-compte";

    private readonly FakeUserAccountRepository accountRepository = new FakeUserAccountRepository();
    private readonly FakePasswordHasher passwordHasher = new FakePasswordHasher();
    private readonly FakeBreachedPasswordChecker breachedPasswordChecker = new FakeBreachedPasswordChecker();
    private readonly FakeEmailSender emailSender = new FakeEmailSender();
    private readonly FakeAttemptCounter requestLimiter = new FakeAttemptCounter(new FakeTimeProvider());
    private readonly FakeTimeProvider clock = new FakeTimeProvider();
    private readonly FakeEmailRequestRepository emailRequests = new FakeEmailRequestRepository();
    private readonly FakeSecurityEventRepository securityEvents = new FakeSecurityEventRepository();
    private readonly FakeDatabaseUnitOfWork unitOfWork;

    // Relie les faux accès à la fausse unité de travail, qui garde leurs changements ensemble.
    public AccountRegistrationServiceTests()
    {
        unitOfWork = new FakeDatabaseUnitOfWork(accountRepository, emailRequests, securityEvents);
    }

    // Crée le service à tester, avec ses faux outils.
    private AccountRegistrationService CreateRegistrationService()
    {
        return new AccountRegistrationService(
            accountRepository,
            emailRequests,
            new DatabaseChangesSavingService(unitOfWork),
            new NewPasswordPolicy(passwordHasher, breachedPasswordChecker),
            requestLimiter,
            clock);
    }

    // Fait un essai pour chaque demande de la file, comme la tâche de fond, avec les vrais textes des e-mails.
    private async Task SendQueuedEmailsAsync()
    {
        var websiteSettings = new PublicWebsiteSettings("https://walletflow.test/");
        var changeEmails = new FrenchAccountChangeEmails();
        var processingService = new EmailRequestProcessingService(
            emailRequests,
            unitOfWork,
            new SecurityJournalService(securityEvents, clock),
            emailSender,
            new LinkEmailPreparation(
                accountRepository, new FakeSecureTokenGenerator(), new FrenchAccountRegistrationEmails(), new FrenchAccountRecoveryEmails(),
                changeEmails, websiteSettings, clock),
            new NoticeEmailPreparation(accountRepository, new FrenchSecurityAlertEmails(), changeEmails, websiteSettings),
            new AlertAndSupportEmailPreparation(
                accountRepository,
                new FakeAlertRepository(),
                new FrenchAlertEmails(),
                new FakeSupportRequestRepository(accountRepository.SavedUsers),
                new FrenchSupportEmails(),
                websiteSettings),
            clock);

        foreach (var request in emailRequests.SavedRequests.ToList())
        {
            await processingService.ProcessAsync(request.Id);
        }
    }

    // La seule demande de la file : son type et son compte.
    private (EmailRequestType Type, Guid? UserId) SingleQueuedRequest()
    {
        var request = Assert.Single(emailRequests.SavedRequests);
        return (request.Type, request.UserId);
    }

    // Le mot de passe est normalisé avant le hachage : tapé sur un autre appareil, il donnera le même résultat (SS §2).
    [Fact]
    public async Task PasswordTypedWithDecomposedAccentIsHashedInItsNormalizedForm()
    {
        var service = CreateRegistrationService();

        await service.RegisterAsync(TestRegistrations.Accepting(TypedEmail, "Mot-De-Passe\u0301-1"));

        Assert.Equal(FakePasswordHasher.HashPrefix + "Mot-De-Passé-1", accountRepository.SavedUsers[0].PasswordHash);
    }

    // Le mot de passe est normalisé avant les règles : 12 signes sans normalisation, mais 11 vrais caractères (SS §2).
    [Fact]
    public async Task PasswordLengthIsCountedAfterTheNormalization()
    {
        var service = CreateRegistrationService();

        var result = await service.RegisterAsync(TestRegistrations.Accepting(TypedEmail, "Abcdefgh-1e\u0301"));

        var refusal = Assert.IsType<AccountRegistrationResult.RefusedByRules>(result);
        Assert.True(refusal.IsPasswordInvalid);
    }

    // Ajoute à la fausse base un compte qui utilise déjà l'adresse de ces tests, avec son ancien jeton.
    private User AddExistingAccount(bool isEmailConfirmed)
    {
        var existingAccount = new User
        {
            Email = Email,
            PasswordHash = OldHash,
            IsEmailConfirmed = isEmailConfirmed
        };
        accountRepository.SavedUsers.Add(existingAccount);
        accountRepository.SavedEmailTokens.Add(new EmailToken
        {
            Type = EmailTokenType.SignupConfirmation,
            TokenHash = "ancienne-empreinte-du-jeton",
            UserId = existingAccount.Id
        });

        return existingAccount;
    }

    [Fact]
    public async Task NewAccountIsSavedWithItsStoredEmailAndItsHashedPassword()
    {
        var service = CreateRegistrationService();

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        var user = Assert.Single(accountRepository.SavedUsers);
        Assert.Equal(Email, user.Email);
        Assert.Equal(FakePasswordHasher.HashPrefix + ValidPassword, user.PasswordHash);
        Assert.Equal(UserRole.User, user.Role);
        Assert.False(user.IsEmailConfirmed);
    }

    // Le compte, ses catégories et la demande de son lien sont enregistrés ensemble. Le lien, lui, n'existe pas encore : la file
    // le crée au moment de l'envoi, et n'en garde aucun (SS §9).
    [Fact]
    public async Task NewAccountReceivesItsEightCategoriesAndItsLinkWaitsInTheQueue()
    {
        var service = CreateRegistrationService();

        await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        var user = Assert.Single(accountRepository.SavedUsers);
        Assert.Equal(8, accountRepository.SavedCategories.Count);

        // Chaque catégorie appartient bien au nouvel utilisateur.
        foreach (var category in accountRepository.SavedCategories)
        {
            Assert.Equal(user.Id, category.UserId);
        }

        Assert.Equal((EmailRequestType.SignupConfirmationLink, (Guid?)user.Id), SingleQueuedRequest());
        Assert.Empty(accountRepository.SavedEmailTokens);
        Assert.Empty(emailSender.SentEmails);
        Assert.Equal(1, unitOfWork.CommittedTransactionCount);
    }

    // À l'envoi, seule l'empreinte du jeton va en base, jamais le jeton lui-même, et le lien est valable 24 heures (SS §2).
    [Fact]
    public async Task NewAccountReceivesConfirmationEmailContainingTheTokenLink()
    {
        var service = CreateRegistrationService();

        await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));
        await SendQueuedEmailsAsync();

        var user = Assert.Single(accountRepository.SavedUsers);
        var token = Assert.Single(accountRepository.SavedEmailTokens);
        Assert.Equal(EmailTokenType.SignupConfirmation, token.Type);
        Assert.Equal(FakeSecureTokenGenerator.FixedHash, token.TokenHash);
        Assert.Equal(user.Id, token.UserId);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddHours(24), token.ExpiresAt);
        Assert.Empty(emailRequests.SavedRequests);

        var email = Assert.Single(emailSender.SentEmails);
        Assert.Equal(Email, email.RecipientAddress);
        Assert.Contains(
            "https://walletflow.test/confirm-email#token=" + FakeSecureTokenGenerator.FixedToken,
            email.Body);

        // L'e-mail dit qu'il faudra saisir le mot de passe, et annonce la vraie durée du lien (GR Auth, SS §2).
        Assert.Contains("saisis le mot de passe", email.Body);
        Assert.Contains("valable 24 heures", email.Body);

        // Un e-mail ne contient jamais de mot de passe (SS §9).
        Assert.DoesNotContain(ValidPassword, email.Body);
    }

    // Une adresse confirmée ne change jamais : son propriétaire est seulement prévenu (SS §2).
    [Fact]
    public async Task ConfirmedAddressChangesNothingAndWarnsItsOwner()
    {
        var service = CreateRegistrationService();
        var confirmedAccount = AddExistingAccount(isEmailConfirmed: true);

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        // La réponse reste la même : seul le propriétaire de l'adresse apprend qu'elle est déjà utilisée.
        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        Assert.Equal((EmailRequestType.SignupAttemptNotice, (Guid?)confirmedAccount.Id), SingleQueuedRequest());
        await SendQueuedEmailsAsync();
        Assert.Single(accountRepository.SavedUsers);
        Assert.Equal(OldHash, confirmedAccount.PasswordHash);
        Assert.Equal("ancienne-empreinte-du-jeton", Assert.Single(accountRepository.SavedEmailTokens).TokenHash);
        var email = Assert.Single(emailSender.SentEmails);
        Assert.Equal(Email, email.RecipientAddress);
        Assert.DoesNotContain("confirm-email", email.Body);
    }

    // Tant que l'adresse n'est pas confirmée, une nouvelle inscription remplace le mot de passe et le lien (GR Auth).
    [Fact]
    public async Task UnconfirmedAddressReceivesNewLinkAndItsPasswordIsReplaced()
    {
        var service = CreateRegistrationService();
        var unconfirmedAccount = AddExistingAccount(isEmailConfirmed: false);

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        Assert.Single(accountRepository.SavedUsers);
        Assert.Equal(FakePasswordHasher.HashPrefix + ValidPassword, unconfirmedAccount.PasswordHash);
        Assert.Empty(accountRepository.SavedCategories);

        // L'ancien lien ne marche plus dès l'enregistrement, avant même que le nouveau parte (GR Auth).
        Assert.Empty(accountRepository.SavedEmailTokens);
        Assert.Equal((EmailRequestType.SignupConfirmationLink, (Guid?)unconfirmedAccount.Id), SingleQueuedRequest());

        await SendQueuedEmailsAsync();
        var token = Assert.Single(accountRepository.SavedEmailTokens);
        Assert.Equal(FakeSecureTokenGenerator.FixedHash, token.TokenHash);
        Assert.Equal(unconfirmedAccount.Id, token.UserId);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddHours(24), token.ExpiresAt);

        var email = Assert.Single(emailSender.SentEmails);
        Assert.Contains("confirm-email#token=" + FakeSecureTokenGenerator.FixedToken, email.Body);
    }

    // Le mot de passe est haché dans les trois cas : sinon, la durée de la réponse révélerait l'état de l'adresse.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExistingAddressStillHashesThePasswordToKeepTheSameDuration(bool isEmailConfirmed)
    {
        var service = CreateRegistrationService();
        AddExistingAccount(isEmailConfirmed);

        await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.Equal(1, passwordHasher.HashedPasswordCount);
    }

    // Deux inscriptions en même temps sur une adresse libre : la dernière remplace la première.
    [Fact]
    public async Task AddressTakenJustBeforeTheSaveByUnconfirmedAccountReceivesNewLink()
    {
        var service = CreateRegistrationService();
        var account = new User { Email = Email, PasswordHash = OldHash };
        accountRepository.ConcurrentAccount = account;

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        Assert.Equal(FakePasswordHasher.HashPrefix + ValidPassword, account.PasswordHash);
        Assert.Equal(account, Assert.Single(accountRepository.SavedUsers));
        Assert.Empty(accountRepository.SavedCategories);
        Assert.Equal((EmailRequestType.SignupConfirmationLink, (Guid?)account.Id), SingleQueuedRequest());
        await SendQueuedEmailsAsync();
        Assert.Contains("confirm-email", Assert.Single(emailSender.SentEmails).Body);
    }

    [Fact]
    public async Task AddressTakenJustBeforeTheSaveByConfirmedAccountWarnsItsOwner()
    {
        var service = CreateRegistrationService();
        var account = new User
        {
            Email = Email,
            PasswordHash = OldHash,
            IsEmailConfirmed = true
        };
        accountRepository.ConcurrentAccount = account;

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        Assert.Equal(OldHash, account.PasswordHash);
        Assert.Equal((EmailRequestType.SignupAttemptNotice, (Guid?)account.Id), SingleQueuedRequest());
        await SendQueuedEmailsAsync();
        Assert.DoesNotContain("confirm-email", Assert.Single(emailSender.SentEmails).Body);
    }

    // Si le compte est confirmé au même instant, son mot de passe ne change pas : le propriétaire est prévenu.
    [Fact]
    public async Task AccountConfirmedJustBeforeThePasswordChangeOnlyWarnsItsOwner()
    {
        var service = CreateRegistrationService();
        var unconfirmedAccount = AddExistingAccount(isEmailConfirmed: false);
        accountRepository.ConfirmBeforePasswordChange = true;

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        Assert.Equal(OldHash, unconfirmedAccount.PasswordHash);
        Assert.Equal("ancienne-empreinte-du-jeton", Assert.Single(accountRepository.SavedEmailTokens).TokenHash);
        Assert.Equal((EmailRequestType.SignupAttemptNotice, (Guid?)unconfirmedAccount.Id), SingleQueuedRequest());
        await SendQueuedEmailsAsync();
        Assert.DoesNotContain("confirm-email", Assert.Single(emailSender.SentEmails).Body);
    }

    // La réponse n'attend pas le serveur d'e-mails : même en panne, l'inscription est acceptée, et son e-mail attend dans la file,
    // qui le réessaie. Rien ne distingue les adresses (SS §2).
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RegistrationIsAcceptedWhileTheEmailServerIsDown(bool? existingAccountIsConfirmed)
    {
        if (existingAccountIsConfirmed is bool isConfirmed)
        {
            AddExistingAccount(isConfirmed);
        }

        emailSender.AlwaysFails = true;
        var service = CreateRegistrationService();

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));
        await SendQueuedEmailsAsync();

        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        var request = Assert.Single(emailRequests.SavedRequests);
        Assert.Equal(1, request.FailedTryCount);
        Assert.Empty(emailSender.SentEmails);
    }

    // Une panne de l'e-mail ne bloque jamais le compte : le lien part quand le serveur d'e-mails revient.
    [Fact]
    public async Task LinkLeavesOnceTheEmailServerIsBack()
    {
        var service = CreateRegistrationService();
        emailSender.AlwaysFails = true;
        await service.RegisterAsync(TestRegistrations.Accepting(TypedEmail, ValidPassword));
        await SendQueuedEmailsAsync();

        emailSender.AlwaysFails = false;
        await SendQueuedEmailsAsync();

        Assert.Contains("confirm-email", Assert.Single(emailSender.SentEmails).Body);
        Assert.Single(accountRepository.SavedEmailTokens);
        Assert.Empty(emailRequests.SavedRequests);
    }

    // Une nouvelle inscription remplace le lien qui attendait encore dans la file : le visiteur ne reçoit qu'un lien, celui qui
    // marche, avec le dernier mot de passe choisi (GR Auth).
    [Fact]
    public async Task NewRegistrationReplacesTheLinkStillWaitingInTheQueue()
    {
        var service = CreateRegistrationService();
        emailSender.AlwaysFails = true;
        await service.RegisterAsync(TestRegistrations.Accepting(TypedEmail, ValidPassword));
        await SendQueuedEmailsAsync();

        emailSender.AlwaysFails = false;
        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, "Autre-Mot-De-Passe-2"));
        var waitingRequest = Assert.Single(emailRequests.SavedRequests);
        await SendQueuedEmailsAsync();

        Assert.IsType<AccountRegistrationResult.Accepted>(result);
        Assert.Equal(0, waitingRequest.FailedTryCount);
        Assert.Contains("confirm-email", Assert.Single(emailSender.SentEmails).Body);
        Assert.Equal(FakePasswordHasher.HashPrefix + "Autre-Mot-De-Passe-2", Assert.Single(accountRepository.SavedUsers).PasswordHash);
        Assert.Empty(emailRequests.SavedRequests);
    }

    // Si d'autres requêtes changent la même adresse à chaque passage, rien n'est écrit, et le visiteur réessaie plus tard.
    [Fact]
    public async Task RegistrationThatNeverSavesWritesNothingAndAsksToRetry()
    {
        var unconfirmedAccount = AddExistingAccount(isEmailConfirmed: false);
        accountRepository.RegistrationConflicts = DatabaseChangesSavingService.MaximumTries;
        var service = CreateRegistrationService();

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.IsType<AccountRegistrationResult.NotSaved>(result);
        Assert.Equal(OldHash, unconfirmedAccount.PasswordHash);
        Assert.Equal("ancienne-empreinte-du-jeton", Assert.Single(accountRepository.SavedEmailTokens).TokenHash);
        Assert.Empty(emailRequests.SavedRequests);
        Assert.Equal(0, unitOfWork.CommittedTransactionCount);
    }

    // Au-delà de la limite par adresse, rien n'est haché, enregistré ni envoyé (SS §6).
    [Fact]
    public async Task RequestOverTheLimitOfTheAddressIsRefusedWithoutDoingAnything()
    {
        var service = CreateRegistrationService();
        requestLimiter.RefusesEveryAttempt = true;

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.IsType<AccountRegistrationResult.TooManyRequests>(result);
        Assert.Equal(0, passwordHasher.HashedPasswordCount);
        Assert.Empty(accountRepository.SavedUsers);
        Assert.Empty(emailRequests.SavedRequests);
    }

    // La limite compte la forme enregistrée : changer les majuscules ne la contourne pas.
    [Fact]
    public async Task LimitOfTheAddressCountsItsStoredForm()
    {
        var service = CreateRegistrationService();

        await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, ValidPassword));

        Assert.Equal((AttemptLimits.SignupPerEmailAddress.Name, Email), Assert.Single(requestLimiter.CountedAttempts));
    }

    // Une demande refusée par les règles n'envoie aucun e-mail : elle ne compte pas dans la limite de l'adresse.
    [Fact]
    public async Task RequestBreakingTheRulesIsNotCountedInTheLimitOfTheAddress()
    {
        var service = CreateRegistrationService();

        await service.RegisterAsync(TestRegistrations.Accepting(TypedEmail, "trop-court"));

        Assert.Empty(requestLimiter.CountedAttempts);
    }

    [Fact]
    public async Task InvalidEmailAddressIsRefusedWithoutSavingOrSendingAnything()
    {
        var service = CreateRegistrationService();

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting("adresse-sans-arobase", ValidPassword));

        var refusal = Assert.IsType<AccountRegistrationResult.RefusedByRules>(result);
        Assert.True(refusal.IsEmailInvalid);
        Assert.False(refusal.IsPasswordInvalid);
        Assert.Empty(accountRepository.SavedUsers);
        Assert.Empty(emailRequests.SavedRequests);
    }

    [Fact]
    public async Task PasswordBreakingTheRulesIsRefusedWithoutHashingOrSavingAnything()
    {
        var service = CreateRegistrationService();

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting(TypedEmail, "trop-court"));

        var refusal = Assert.IsType<AccountRegistrationResult.RefusedByRules>(result);
        Assert.True(refusal.IsPasswordInvalid);
        Assert.False(refusal.IsEmailInvalid);
        Assert.Equal(0, passwordHasher.HashedPasswordCount);
        Assert.Empty(accountRepository.SavedUsers);
        Assert.Empty(emailRequests.SavedRequests);
    }

    [Fact]
    public async Task BothErrorsAreReturnedTogetherWhenEmailAndPasswordAreInvalid()
    {
        var service = CreateRegistrationService();

        var result = await service.RegisterAsync(
            TestRegistrations.Accepting("adresse-sans-arobase", "trop-court"));

        var refusal = Assert.IsType<AccountRegistrationResult.RefusedByRules>(result);
        Assert.True(refusal.IsEmailInvalid);
        Assert.True(refusal.IsPasswordInvalid);
    }

    // SS §2 : un mot de passe des fuites connues est refusé avant tout : rien n'est écrit, aucun e-mail ne part, et la demande
    // ne compte pas dans la limite de l'adresse. Le refus est le même que l'adresse soit libre ou déjà utilisée.
    [Fact]
    public async Task BreachedPasswordIsRefusedBeforeAnythingHappens()
    {
        var usedAccount = new User { Email = Email, PasswordHash = OldHash, IsEmailConfirmed = true };
        accountRepository.SavedUsers.Add(usedAccount);
        breachedPasswordChecker.AddBreachedPassword(ValidPassword);
        var service = CreateRegistrationService();

        var usedAddress = await service.RegisterAsync(TestRegistrations.Accepting(TypedEmail, ValidPassword));
        var freeAddress = await service.RegisterAsync(TestRegistrations.Accepting("libre@exemple.test", ValidPassword));

        Assert.IsType<AccountRegistrationResult.PasswordBreached>(usedAddress);
        Assert.IsType<AccountRegistrationResult.PasswordBreached>(freeAddress);
        Assert.Equal(usedAccount, Assert.Single(accountRepository.SavedUsers));
        Assert.Equal(OldHash, usedAccount.PasswordHash);
        Assert.Empty(emailRequests.SavedRequests);
        Assert.Empty(requestLimiter.CountedAttempts);
        Assert.Equal(0, passwordHasher.HashedPasswordCount);
    }

    // Un mot de passe refusé par les règles n'est même pas cherché dans les fuites.
    [Fact]
    public async Task PasswordBreakingTheRulesIsNeverSentToTheBreachSearch()
    {
        var result = await CreateRegistrationService().RegisterAsync(TestRegistrations.Accepting(TypedEmail, "trop-court"));

        Assert.IsType<AccountRegistrationResult.RefusedByRules>(result);
        Assert.Equal(0, breachedPasswordChecker.CheckCount);
    }
}
