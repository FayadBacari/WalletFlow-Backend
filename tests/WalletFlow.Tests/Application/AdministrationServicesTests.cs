using System.Net;
using WalletFlow.Application.Administration;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Application;

// Vérifie les cas d'utilisation de l'administration (GR Admin, SS §2, §8 et §11) avec de fausses bases et un faux Keycloak :
// l'accès réservé à l'administrateur, la recherche d'un compte, le déblocage, le lien qui désactive la double authentification,
// les réponses aux demandes et les statistiques. Chaque changement et chaque recherche sont notés au journal, avec le compte visé.
// Le rôle reste en base ; le blocage, la double authentification et la date du mot de passe se lisent chez Keycloak.
public class AdministrationServicesTests
{
    private static readonly IPAddress IpAddress = IPAddress.Parse("203.0.113.40");

    private readonly FakeUserAccountRepository accounts = new FakeUserAccountRepository();
    private readonly FakeKeycloakAccounts keycloak = new FakeKeycloakAccounts();
    private readonly FakeSecurityEventRepository journal = new FakeSecurityEventRepository();
    private readonly FakeEmailRequestRepository emailRequests = new FakeEmailRequestRepository();
    private readonly FakeBankConnectionRepository bank = new FakeBankConnectionRepository();
    private readonly FakeSupportRequestRepository support;
    private readonly FakeAdministrationRepository administration;
    private readonly FakeTimeProvider clock = new FakeTimeProvider();
    private readonly FakeDatabaseUnitOfWork unitOfWork;
    private readonly User administrator;

    // Garde l'administrateur, avec la double authentification activée chez Keycloak, dans les fausses bases reliées à l'unité de
    // travail.
    public AdministrationServicesTests()
    {
        support = new FakeSupportRequestRepository(accounts.SavedUsers);
        administration = new FakeAdministrationRepository(support, bank);
        unitOfWork = new FakeDatabaseUnitOfWork(accounts, journal, emailRequests, support, administration);
        administrator = AddAccount("admin@exemple.test", UserRole.Administrator, withTwoFactor: true);
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private SecurityJournalService CreateJournal()
    {
        return new SecurityJournalService(journal, clock);
    }

    private DatabaseChangesSavingService CreateSaving()
    {
        return new DatabaseChangesSavingService(unitOfWork);
    }

    // Garde un profil avec cette adresse et ce rôle, et son compte dans le faux Keycloak : avec la double authentification si le
    // test la demande, et un mot de passe choisi il y a 30 jours.
    private User AddAccount(string email, UserRole role = UserRole.User, bool withTwoFactor = false)
    {
        var account = new User { Email = email, Role = role, KeycloakSubject = Guid.NewGuid() };
        accounts.SavedUsers.Add(account);
        var keycloakAccount = keycloak.Add(account.KeycloakSubject, email);
        keycloakAccount.IsTwoFactorEnabled = withTwoFactor;
        keycloakAccount.PasswordSetAt = Now.AddDays(-30);

        return account;
    }

    // Le compte de ce profil dans le faux Keycloak.
    private FakeKeycloakAccounts.FakeAccount KeycloakAccountOf(User account)
    {
        return keycloak.Get(account.KeycloakSubject)!;
    }

    // Garde une demande de ce compte, ou d'un visiteur si le compte est null, dans cet état.
    private SupportRequest AddRequest(User? author, SupportRequestStatus status = SupportRequestStatus.Sent, int daysAgo = 1)
    {
        var request = new SupportRequest
        {
            Message = "Bonjour, j'ai perdu mon téléphone.",
            ContactEmail = author == null ? "visiteur@exemple.test" : null,
            Status = status,
            SentAt = Now.AddDays(-daysAgo),
            UserId = author?.Id
        };
        support.SavedRequests.Add(request);

        return request;
    }

    // Les actions de l'administrateur notées au journal.
    private List<SecurityEvent> AdminActions()
    {
        return journal.SavedSecurityEvents.Where(securityEvent => securityEvent.Type == SecurityEventType.AdminAction).ToList();
    }

    // Vérifie qu'une seule action de l'administrateur est notée, réussie, avec son adresse IP et ce compte visé.
    private void AssertSingleAdminAction(Guid? targetAccountId)
    {
        var action = Assert.Single(AdminActions());
        Assert.Equal(
            (SecurityEventResult.Success, (Guid?)administrator.Id, targetAccountId, IpAddress),
            (action.Result, action.UserId, action.TargetUserId, action.IpAddress));
    }

    // --- Accès

    // Seul un administrateur qui a la double authentification chez Keycloak utilise l'administration. Le rôle est relu à chaque
    // fois, et une panne de Keycloak ne laisse jamais passer.
    [Fact]
    public async Task OnlyAnAdministratorWithTwoFactorGetsIn()
    {
        var user = AddAccount("utilisateur@exemple.test", withTwoFactor: true);
        var administratorWithoutTwoFactor = AddAccount("admin-sans-double-auth@exemple.test", UserRole.Administrator);
        var accessService = new AdministratorAccessService(accounts, keycloak);

        Assert.Equal(AdministratorAccess.Granted, await accessService.CheckAsync(administrator.Id, Now));
        Assert.Equal(AdministratorAccess.TwoFactorRequired, await accessService.CheckAsync(administratorWithoutTwoFactor.Id, Now));
        Assert.Equal(AdministratorAccess.NotAdministrator, await accessService.CheckAsync(user.Id, Now));
        Assert.Equal(AdministratorAccess.NotAdministrator, await accessService.CheckAsync(Guid.NewGuid(), Now));

        keycloak.IsDown = true;
        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => accessService.CheckAsync(administrator.Id, Now));
        keycloak.IsDown = false;

        EntityValues.WriteProperty(administrator, nameof(User.Role), UserRole.User);
        Assert.Equal(AdministratorAccess.NotAdministrator, await accessService.CheckAsync(administrator.Id, Now));
    }

    // Une connexion plus ancienne que l'activation de la double authentification ne s'en est pas servie : elle est refusée, et
    // l'administrateur doit se reconnecter. « auth_time » compte en secondes entières : la seconde même de l'activation passe.
    [Fact]
    public async Task ALoginOlderThanTheTwoFactorIsRefused()
    {
        var enabledAt = new DateTime(2026, 12, 4, 10, 0, 0, 700, DateTimeKind.Utc);
        keycloak.Get(administrator.KeycloakSubject)!.TwoFactorEnabledAt = enabledAt;
        var accessService = new AdministratorAccessService(accounts, keycloak);

        Assert.Equal(AdministratorAccess.LoginBeforeTwoFactor,
            await accessService.CheckAsync(administrator.Id, new DateTime(2026, 12, 4, 9, 59, 59, DateTimeKind.Utc)));
        Assert.Equal(AdministratorAccess.LoginBeforeTwoFactor, await accessService.CheckAsync(administrator.Id, enabledAt.AddDays(-30)));
        Assert.Equal(AdministratorAccess.Granted,
            await accessService.CheckAsync(administrator.Id, new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(AdministratorAccess.Granted, await accessService.CheckAsync(administrator.Id, enabledAt.AddMinutes(5)));

        // Une activation sans date ne dit pas si la connexion l'a suivie : l'administration reste fermée.
        keycloak.Get(administrator.KeycloakSubject)!.IsTwoFactorUndated = true;
        Assert.Equal(AdministratorAccess.TwoFactorRequired, await accessService.CheckAsync(administrator.Id, enabledAt.AddMinutes(5)));
        keycloak.Get(administrator.KeycloakSubject)!.IsTwoFactorUndated = false;

        // Sans double authentification, l'heure de la connexion ne change rien : il faut d'abord l'activer.
        keycloak.Get(administrator.KeycloakSubject)!.IsTwoFactorEnabled = false;
        Assert.Equal(AdministratorAccess.TwoFactorRequired, await accessService.CheckAsync(administrator.Id, enabledAt.AddMinutes(5)));
    }

    // --- Recherche d'un compte

    // L'adresse est cherchée exactement chez Keycloak, une fois mise en minuscules ; le compte trouvé vient avec son blocage et
    // sa double authentification chez Keycloak, et la recherche est notée au journal avec lui.
    [Fact]
    public async Task SearchFindsTheExactAddressAndIsJournaledWithTheAccount()
    {
        var account = AddAccount("utilisateur@exemple.test", withTwoFactor: true);
        KeycloakAccountOf(account).IsLocked = true;
        AddAccount("utilisateur2@exemple.test");

        var result = await new AdminAccountSearchService(accounts, keycloak, CreateJournal())
            .SearchAsync(administrator.Id, "  Utilisateur@Exemple.TEST ", IpAddress);

        var found = Assert.IsType<AdminAccountSearchResult.Found>(result);
        Assert.Equal(new AdminAccountView(account.Id, "utilisateur@exemple.test", AccountState.Locked, true), found.Account);
        AssertSingleAdminAction(account.Id);
    }

    // Une recherche sans résultat est notée aussi, sans compte visé. Un début d'adresse ne trouve rien : pas de parcours.
    [Theory]
    [InlineData("inconnu@exemple.test")]
    [InlineData("utilisateur@exemple.tes")]
    public async Task SearchWithoutAccountIsJournaledWithoutTarget(string typedEmail)
    {
        AddAccount("utilisateur@exemple.test");

        var result = await new AdminAccountSearchService(accounts, keycloak, CreateJournal()).SearchAsync(administrator.Id, typedEmail, IpAddress);

        Assert.IsType<AdminAccountSearchResult.NotFound>(result);
        AssertSingleAdminAction(null);
    }

    // Une adresse mal formée n'est pas cherchée, et ne laisse rien au journal.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("utilisateur")]
    [InlineData("%@exemple.test")]
    public async Task MalformedAddressIsNotSearched(string? typedEmail)
    {
        var result = await new AdminAccountSearchService(accounts, keycloak, CreateJournal()).SearchAsync(administrator.Id, typedEmail, IpAddress);

        Assert.IsType<AdminAccountSearchResult.EmailBreaksRules>(result);
        Assert.Empty(journal.SavedSecurityEvents);
    }

    // Un compte se trouve par l'adresse qu'il porte chez Keycloak, pas par sa copie en base, qui peut avoir un temps de retard
    // (D9) : l'ancienne adresse ne trouve plus rien.
    [Fact]
    public async Task SearchFindsAnAccountByItsAddressAtKeycloak()
    {
        var account = AddAccount("ancienne@exemple.test");
        KeycloakAccountOf(account).Email = "nouvelle@exemple.test";
        var service = new AdminAccountSearchService(accounts, keycloak, CreateJournal());

        Assert.IsType<AdminAccountSearchResult.NotFound>(await service.SearchAsync(administrator.Id, "ancienne@exemple.test", IpAddress));
        Assert.Equal(account.Id, Assert.IsType<AdminAccountSearchResult.Found>(await service.SearchAsync(administrator.Id, "nouvelle@exemple.test", IpAddress)).Account.Id);
    }

    // Un compte Keycloak qui ne s'est jamais connecté à l'application est trouvé comme une inscription : son identifiant, son
    // adresse, sa confirmation et sa date. La recherche est notée au journal, sans compte visé.
    [Fact]
    public async Task SearchFindsASignupWithoutProfile()
    {
        var subject = Guid.NewGuid();
        keycloak.Add(subject, "inscrit@exemple.test", isEmailConfirmed: false, createdAt: Now.AddDays(-3));

        var result = await new AdminAccountSearchService(accounts, keycloak, CreateJournal()).SearchAsync(administrator.Id, "Inscrit@Exemple.test", IpAddress);

        var found = Assert.IsType<AdminAccountSearchResult.SignupFound>(result);
        Assert.Equal(new AdminSignupView(subject, "inscrit@exemple.test", false, Now.AddDays(-3)), found.Signup);
        AssertSingleAdminAction(null);
    }

    // L'administrateur efface chez Keycloak une inscription sans profil, et le journal le note. Un compte inconnu de Keycloak donne
    // NotFound ; un compte qui a un profil n'est jamais effacé d'ici ; Keycloak en panne : rien n'est effacé ni noté.
    [Fact]
    public async Task OnlyASignupWithoutProfileIsDeletedByTheAdministrator()
    {
        var signup = Guid.NewGuid();
        keycloak.Add(signup, "inscrit@exemple.test");
        var withProfile = AddAccount("relie@exemple.test");
        var service = new AdminSignupDeletionService(keycloak, accounts, CreateJournal());

        Assert.IsType<AdminSignupDeletionResult.HasProfile>(await service.DeleteAsync(administrator.Id, withProfile.KeycloakSubject, IpAddress));
        Assert.IsType<AdminSignupDeletionResult.NotFound>(await service.DeleteAsync(administrator.Id, Guid.NewGuid(), IpAddress));
        Assert.Empty(keycloak.Deleted);
        Assert.Empty(journal.SavedSecurityEvents);

        keycloak.IsDown = true;
        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => service.DeleteAsync(administrator.Id, signup, IpAddress));
        Assert.Empty(journal.SavedSecurityEvents);
        keycloak.IsDown = false;

        Assert.IsType<AdminSignupDeletionResult.Deleted>(await service.DeleteAsync(administrator.Id, signup, IpAddress));
        Assert.Equal([signup], keycloak.Deleted.ToList());
        AssertSingleAdminAction(null);
        Assert.IsType<AdminSignupDeletionResult.NotFound>(await service.DeleteAsync(administrator.Id, signup, IpAddress));
    }

    // --- Déblocage

    // Le déblocage lève le blocage chez Keycloak, sans connecter personne. Il est noté deux fois : déblocage du compte, et action
    // de l'administrateur sur ce compte.
    [Fact]
    public async Task UnlockLiftsTheKeycloakLockAndIsJournaledTwice()
    {
        var account = AddAccount("bloque@exemple.test");
        KeycloakAccountOf(account).IsLocked = true;

        var result = await new AdminAccountUnlockService(accounts, keycloak, CreateSaving(), CreateJournal()).UnlockAsync(administrator.Id, account.Id, IpAddress);

        var unlocked = Assert.IsType<AdminAccountUnlockResult.Unlocked>(result);
        Assert.Equal(AccountState.Active, unlocked.Account.State);
        Assert.Equal([account.KeycloakSubject], keycloak.Unlocked);
        var unlockEvent = Assert.Single(journal.SavedSecurityEvents, securityEvent => securityEvent.Type == SecurityEventType.Unlock);
        Assert.Equal((SecurityEventResult.Success, (Guid?)account.Id, (Guid?)null), (unlockEvent.Result, unlockEvent.UserId, unlockEvent.TargetUserId));
        AssertSingleAdminAction(account.Id);
    }

    // Un compte qui n'est pas bloqué chez Keycloak n'est pas touché ; rien n'est noté.
    [Fact]
    public async Task AccountThatIsNotLockedIsLeftAlone()
    {
        var account = AddAccount("essais@exemple.test");

        var result = await new AdminAccountUnlockService(accounts, keycloak, CreateSaving(), CreateJournal()).UnlockAsync(administrator.Id, account.Id, IpAddress);

        Assert.IsType<AdminAccountUnlockResult.NotLocked>(result);
        Assert.Empty(keycloak.Unlocked);
        Assert.Empty(journal.SavedSecurityEvents);
    }

    // Un profil inconnu, ou dont le compte Keycloak a disparu, n'est pas débloqué.
    [Fact]
    public async Task UnknownAccountIsNotUnlocked()
    {
        var withoutKeycloakAccount = new User { Email = "sans-keycloak@exemple.test", KeycloakSubject = Guid.NewGuid() };
        accounts.SavedUsers.Add(withoutKeycloakAccount);
        var service = new AdminAccountUnlockService(accounts, keycloak, CreateSaving(), CreateJournal());

        Assert.IsType<AdminAccountUnlockResult.NotFound>(await service.UnlockAsync(administrator.Id, Guid.NewGuid(), IpAddress));
        Assert.IsType<AdminAccountUnlockResult.NotFound>(await service.UnlockAsync(administrator.Id, withoutKeycloakAccount.Id, IpAddress));
        Assert.Empty(keycloak.Unlocked);
        Assert.Empty(journal.SavedSecurityEvents);
    }

    // --- Lien qui désactive la double authentification

    // Le lien entre dans la file pour le compte, sans être créé : l'administrateur ne le voit jamais. Un mot de passe de 7 jours
    // pile suffit.
    [Fact]
    public async Task LinkIsQueuedForTheAccountAndJournaled()
    {
        var account = AddAccount("perdu@exemple.test", withTwoFactor: true);
        KeycloakAccountOf(account).PasswordSetAt = Now - TwoFactorAuthenticationRules.MinimumPasswordAgeForSupportLink;

        var result = await CreateLinkService().SendAsync(administrator.Id, account.Id, IpAddress);

        Assert.IsType<AdminTwoFactorLinkResult.Sent>(result);
        var request = Assert.Single(emailRequests.SavedRequests);
        Assert.Equal(
            (EmailRequestType.TwoFactorDeactivationLink, (Guid?)account.Id, (string?)null),
            (request.Type, request.UserId, request.EmailAddress));
        Assert.Empty(accounts.SavedEmailTokens);
        AssertSingleAdminAction(account.Id);
    }

    // Un mot de passe changé il y a moins de 7 jours, ou dont Keycloak ne donne pas la date : le lien ne marcherait pas, et un
    // changement récent est le signe d'un voleur de la boîte mail. Rien ne part, et rien n'est noté.
    [Fact]
    public async Task RecentOrUnknownPasswordChangeStopsTheLink()
    {
        var account = AddAccount("vole@exemple.test", withTwoFactor: true);
        var keycloakAccount = KeycloakAccountOf(account);

        keycloakAccount.PasswordSetAt = Now - TwoFactorAuthenticationRules.MinimumPasswordAgeForSupportLink + TimeSpan.FromSeconds(1);
        var recent = await CreateLinkService().SendAsync(administrator.Id, account.Id, IpAddress);
        keycloakAccount.PasswordSetAt = null;
        var unknown = await CreateLinkService().SendAsync(administrator.Id, account.Id, IpAddress);

        Assert.IsType<AdminTwoFactorLinkResult.PasswordChangedRecently>(recent);
        Assert.IsType<AdminTwoFactorLinkResult.PasswordChangedRecently>(unknown);
        Assert.Empty(emailRequests.SavedRequests);
        Assert.Empty(AdminActions());
    }

    // Sans double authentification chez Keycloak, il n'y a rien à désactiver ; un compte inconnu n'existe pas. Keycloak en panne :
    // rien ne part.
    [Fact]
    public async Task LinkNeedsAnAccountWithTwoFactor()
    {
        var account = AddAccount("sans-double-auth@exemple.test");
        var withTwoFactor = AddAccount("avec-double-auth@exemple.test", withTwoFactor: true);

        Assert.IsType<AdminTwoFactorLinkResult.TwoFactorNotEnabled>(await CreateLinkService().SendAsync(administrator.Id, account.Id, IpAddress));
        Assert.IsType<AdminTwoFactorLinkResult.NotFound>(await CreateLinkService().SendAsync(administrator.Id, Guid.NewGuid(), IpAddress));
        keycloak.IsDown = true;
        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => CreateLinkService().SendAsync(administrator.Id, withTwoFactor.Id, IpAddress));
        Assert.Empty(emailRequests.SavedRequests);
        Assert.Empty(journal.SavedSecurityEvents);
    }

    // Le compte est contrôlé à l'enregistrement : une connexion qui annule sa suppression juste avant fait tout relire, et le lien
    // n'entre qu'une fois dans la file, avec une seule action notée.
    [Fact]
    public async Task ConcurrentAccountChangeReplaysTheSendingOnce()
    {
        var account = AddAccount("perdu@exemple.test", withTwoFactor: true);
        account.RequestDeletion(Now.AddDays(-1));
        accounts.DeletionCancelledBeforeCheckedSave = true;

        var result = await CreateLinkService().SendAsync(administrator.Id, account.Id, IpAddress);

        Assert.IsType<AdminTwoFactorLinkResult.Sent>(result);
        Assert.Null(account.DeletionRequestedAt);
        Assert.Single(emailRequests.SavedRequests);
        AssertSingleAdminAction(account.Id);
    }

    private AdminTwoFactorLinkService CreateLinkService()
    {
        return new AdminTwoFactorLinkService(accounts, keycloak, emailRequests, CreateSaving(), CreateJournal(), clock);
    }

    // --- Réponses aux demandes

    // La réponse est gardée, son e-mail entre dans la file lié à elle, et la demande passe « en cours ». L'action vise le compte
    // qui a écrit la demande.
    [Fact]
    public async Task AnswerIsSavedEmailedAndPutsTheRequestInProgress()
    {
        var author = AddAccount("auteur@exemple.test");
        var request = AddRequest(author);

        var result = await CreateSupportService().AnswerAsync(administrator.Id, request.Id, "  Voici la marche à suivre.\r\nBonne journée. ", IpAddress);

        var answered = Assert.IsType<AdminSupportAnswerResult.Answered>(result);
        Assert.Equal(SupportRequestStatus.InProgress, answered.Request.Status);
        Assert.Equal("auteur@exemple.test", answered.Request.ReplyAddress);
        var response = Assert.Single(support.SavedResponses);
        Assert.Equal((request.Id, "Voici la marche à suivre.\nBonne journée.", Now), (response.SupportRequestId, response.Content, response.SentAt));
        var email = Assert.Single(emailRequests.SavedRequests);
        Assert.Equal((EmailRequestType.SupportResponse, (Guid?)response.Id, (Guid?)null), (email.Type, email.SupportResponseId, email.UserId));
        AssertSingleAdminAction(author.Id);
    }

    // La demande d'un visiteur se répond aussi : l'action ne vise aucun compte, et l'adresse est celle du visiteur.
    [Fact]
    public async Task AnswerToAVisitorTargetsNoAccount()
    {
        var request = AddRequest(null);

        var result = await CreateSupportService().AnswerAsync(administrator.Id, request.Id, "Ton compte est débloqué.", IpAddress);

        Assert.Equal("visiteur@exemple.test", Assert.IsType<AdminSupportAnswerResult.Answered>(result).Request.ReplyAddress);
        AssertSingleAdminAction(null);
    }

    // Une réponse rouvre une demande résolue (GR Admin) : elle redevient « en cours ».
    [Fact]
    public async Task AnswerReopensAResolvedRequest()
    {
        var request = AddRequest(AddAccount("auteur@exemple.test"), SupportRequestStatus.Resolved);

        var result = await CreateSupportService().AnswerAsync(administrator.Id, request.Id, "Un dernier conseil.", IpAddress);

        Assert.Equal(SupportRequestStatus.InProgress, Assert.IsType<AdminSupportAnswerResult.Answered>(result).Request.Status);
        Assert.Equal(SupportRequestStatus.InProgress, request.Status);
    }

    // Une réponse et une demande résolue au même instant passent l'une après l'autre : la réponse relit la demande résolue,
    // et la rouvre. Sa réponse n'est gardée qu'une fois.
    [Fact]
    public async Task AnswerAfterAConcurrentResolutionReopensTheRequest()
    {
        var request = AddRequest(AddAccount("auteur@exemple.test"), SupportRequestStatus.InProgress);
        administration.RequestResolvedBeforeSave = request.Id;

        var result = await CreateSupportService().AnswerAsync(administrator.Id, request.Id, "Réponse", IpAddress);

        Assert.IsType<AdminSupportAnswerResult.Answered>(result);
        Assert.Equal(SupportRequestStatus.InProgress, request.Status);
        Assert.Single(support.SavedResponses);
        Assert.Single(emailRequests.SavedRequests);
        Assert.Single(AdminActions());
    }

    // Un texte vide, ou qui contient un caractère invisible, est refusé ; rien n'est gardé ni noté.
    public static TheoryData<string?> ContentsThatBreakTheRules()
    {
        return new TheoryData<string?> { (string?)null, "   ", "a" + (char)0x202E + "b", new string('a', 5001) };
    }

    [Theory]
    [MemberData(nameof(ContentsThatBreakTheRules))]
    public async Task AnswerThatBreaksTheRulesIsRefused(string? content)
    {
        var request = AddRequest(AddAccount("auteur@exemple.test"));

        var result = await CreateSupportService().AnswerAsync(administrator.Id, request.Id, content, IpAddress);

        Assert.IsType<AdminSupportAnswerResult.ContentBreaksRules>(result);
        Assert.Empty(support.SavedResponses);
        Assert.Empty(journal.SavedSecurityEvents);
        Assert.Equal(SupportRequestStatus.Sent, request.Status);
    }

    [Fact]
    public async Task AnswerToAnUnknownRequestIsNotFound()
    {
        var result = await CreateSupportService().AnswerAsync(administrator.Id, Guid.NewGuid(), "Réponse", IpAddress);

        Assert.IsType<AdminSupportAnswerResult.NotFound>(result);
        Assert.Empty(journal.SavedSecurityEvents);
        Assert.Empty(emailRequests.SavedRequests);
    }

    // Au bout de 10 passages en conflit, rien n'est gardé.
    [Fact]
    public async Task EndlessConflictsSaveNoAnswer()
    {
        var request = AddRequest(AddAccount("auteur@exemple.test"));
        administration.Conflicts = 10;

        var result = await CreateSupportService().AnswerAsync(administrator.Id, request.Id, "Réponse", IpAddress);

        Assert.IsType<AdminSupportAnswerResult.NotSaved>(result);
        Assert.Empty(support.SavedResponses);
        Assert.Equal(SupportRequestStatus.Sent, request.Status);
    }

    // L'administrateur marque résolue une demande, avec ou sans réponse ; l'action vise le compte de la demande.
    [Theory]
    [InlineData(SupportRequestStatus.Sent)]
    [InlineData(SupportRequestStatus.InProgress)]
    public async Task RequestIsResolvedAndJournaled(SupportRequestStatus status)
    {
        var author = AddAccount("auteur@exemple.test");
        var request = AddRequest(author, status);

        var result = await CreateSupportService().ResolveAsync(administrator.Id, request.Id, IpAddress);

        Assert.Equal(SupportRequestStatus.Resolved, Assert.IsType<AdminSupportResolutionResult.Resolved>(result).Request.Status);
        Assert.Equal(SupportRequestStatus.Resolved, request.Status);
        AssertSingleAdminAction(author.Id);
    }

    // Une demande déjà résolue ne change pas, et rien n'est noté ; une demande inconnue n'existe pas.
    [Fact]
    public async Task ResolvedOrUnknownRequestIsNotResolvedAgain()
    {
        var request = AddRequest(AddAccount("auteur@exemple.test"), SupportRequestStatus.Resolved);

        Assert.IsType<AdminSupportResolutionResult.AlreadyResolved>(await CreateSupportService().ResolveAsync(administrator.Id, request.Id, IpAddress));
        Assert.IsType<AdminSupportResolutionResult.NotFound>(await CreateSupportService().ResolveAsync(administrator.Id, Guid.NewGuid(), IpAddress));
        Assert.Empty(journal.SavedSecurityEvents);
    }

    // La liste d'un état vient la plus ancienne d'abord, avec l'adresse où répondre et le nombre de réponses.
    [Fact]
    public async Task ListOfAStatusIsOldestFirst()
    {
        var author = AddAccount("auteur@exemple.test");
        var newer = AddRequest(author, daysAgo: 1);
        var older = AddRequest(null, daysAgo: 3);
        AddRequest(author, SupportRequestStatus.Resolved, daysAgo: 5);
        support.SavedResponses.Add(new SupportResponse { Content = "Réponse", SentAt = Now, SupportRequestId = newer.Id });

        var list = await CreateSupportService().ListAsync(SupportRequestStatus.Sent);

        Assert.Equal(
            new List<AdminSupportRequestItem>
            {
                new AdminSupportRequestItem(older.Id, older.SentAt, SupportRequestStatus.Sent, "visiteur@exemple.test", null, 0),
                new AdminSupportRequestItem(newer.Id, newer.SentAt, SupportRequestStatus.Sent, "auteur@exemple.test", author.Id, 1)
            },
            list);
    }

    private AdminSupportService CreateSupportService()
    {
        return new AdminSupportService(administration, emailRequests, CreateSaving(), CreateJournal(), clock);
    }

    // --- Statistiques

    // Les profils par état, les connexions actives et les demandes par état. Un blocage chez Keycloak ne change pas l'état compté
    // en base. Aucun chiffre ne porte sur l'argent.
    [Fact]
    public async Task StatisticsCountAccountsConnectionsAndRequests()
    {
        var active = AddAccount("actif@exemple.test");
        var locked = AddAccount("bloque@exemple.test");
        KeycloakAccountOf(locked).IsLocked = true;
        var leaving = AddAccount("suppression@exemple.test");
        leaving.RequestDeletion(Now.AddDays(-1));
        bank.SavedConnections.Add(new BankConnection { ExternalConnectionId = "c1", BankName = "Banque", AuthorizationExpiresAt = Now.AddDays(90), UserId = active.Id });
        bank.SavedConnections.Add(new BankConnection
        {
            ExternalConnectionId = "c2",
            BankName = "Banque",
            AuthorizationExpiresAt = Now.AddDays(-1),
            UserId = active.Id,
            Status = BankConnectionStatus.Expired
        });
        AddRequest(null);
        AddRequest(active);
        AddRequest(active, SupportRequestStatus.InProgress);
        AddRequest(null, SupportRequestStatus.Resolved);

        var statistics = await new AdminStatisticsService(administration, keycloak, clock).ReadAsync();

        Assert.Equal(new AdministrationStatistics(3, 1, 1, 2, 1, 1, 0, 0), statistics);
    }

    // Les inscriptions non confirmées sont celles de Keycloak, qui n'ont pas encore de profil : un profil a toujours une adresse
    // confirmée.
    [Fact]
    public async Task StatisticsCountKeycloakSignups()
    {
        keycloak.Add(Guid.NewGuid(), "inscription-1@exemple.test", isEmailConfirmed: false);
        keycloak.Add(Guid.NewGuid(), "inscription-2@exemple.test", isEmailConfirmed: false);
        keycloak.Add(Guid.NewGuid(), "confirme@exemple.test");

        var statistics = await new AdminStatisticsService(administration, keycloak, clock).ReadAsync();

        Assert.Equal(2, statistics.NotConfirmedAccounts);
    }

    // Les blocages des 30 derniers jours sont ceux de Keycloak : un blocage d'il y a 30 jours pile compte, un plus ancien non.
    // Keycloak en panne : pas de chiffre faux.
    [Fact]
    public async Task StatisticsCountTheLockoutsOfTheLast30Days()
    {
        var limit = Now - AdminStatisticsService.LockoutPeriod;
        keycloak.Lockouts.Enqueue(limit);
        keycloak.Lockouts.Enqueue(Now.AddDays(-2));
        keycloak.Lockouts.Enqueue(limit.AddTicks(-1));

        var statistics = await new AdminStatisticsService(administration, keycloak, clock).ReadAsync();

        Assert.Equal(2, statistics.RecentLockouts);

        keycloak.IsDown = true;
        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => new AdminStatisticsService(administration, keycloak, clock).ReadAsync());
    }
}
