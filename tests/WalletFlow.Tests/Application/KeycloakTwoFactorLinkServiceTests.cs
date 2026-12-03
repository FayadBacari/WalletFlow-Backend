using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Application.AccountServicesWithFakeTools;

namespace WalletFlow.Tests.Application;

// Vérifie le lien du support qui désactive la double authentification d'un compte Keycloak (GR Auth, GR Admin, SS §2), avec de
// faux outils : le mot de passe vérifié par Keycloak, 5 essais au plus, un mot de passe d'au moins 7 jours, et les courses entre
// deux requêtes sur le même lien.
public class KeycloakTwoFactorLinkServiceTests
{
    private const string KeycloakPassword = "Mot-De-Passe-Keycloak-1";
    private const string WrongPassword = "Mauvais-Mot-De-Passe-2";

    private readonly AccountServicesWithFakeTools tools = new AccountServicesWithFakeTools();
    private readonly User account;
    private readonly FakeKeycloakAccounts.FakeAccount keycloakAccount;
    private readonly string linkToken;
    private readonly EmailToken link;

    // Un compte dont la double authentification est activée chez Keycloak, avec un mot de passe de 30 jours, et le lien que le
    // support lui a fait envoyer.
    public KeycloakTwoFactorLinkServiceTests()
    {
        account = tools.AddAccount();
        keycloakAccount = tools.Keycloak.Get(account.KeycloakSubject)!;
        keycloakAccount.IsTwoFactorEnabled = true;
        keycloakAccount.PasswordSetAt = tools.Now.AddDays(-30);
        var generated = tools.TokenGenerator.GenerateToken();
        linkToken = generated.Token;
        link = new EmailToken(EmailTokenType.TwoFactorDeactivation, generated.Hash, tools.Now.AddHours(24), account.Id);
        tools.AccountRepository.SavedEmailTokens.Add(link);
    }

    // Essaie ce mot de passe sur le lien.
    private async Task<TwoFactorSupportLinkResult> TryAsync(string password, string? token = null)
    {
        var service = new KeycloakTwoFactorLinkService(
            tools.AccountRepository,
            tools.Keycloak,
            tools.CreateSavingService(),
            tools.TokenGenerator,
            tools.EmailRequests,
            tools.CreateSecurityJournal(),
            tools.Clock);

        return await service.DeactivateAsync(token ?? linkToken, password, IpAddress);
    }

    // Le bon mot de passe retire chez Keycloak l'application et les codes, ferme toutes les sessions du compte, marque le lien
    // utilisé, met l'alerte dans la file et note la désactivation au journal, avec l'adresse IP.
    [Fact]
    public async Task RightPasswordDeactivatesAtKeycloakAndSendsTheAlert()
    {
        var result = await TryAsync(KeycloakPassword);

        Assert.IsType<TwoFactorSupportLinkResult.Deactivated>(result);
        Assert.False(keycloakAccount.IsTwoFactorEnabled);
        Assert.Equal([account.KeycloakSubject], tools.Keycloak.TwoFactorRemoved);
        Assert.Equal([account.KeycloakSubject], tools.Keycloak.LoggedOut);
        Assert.Equal((tools.Now, (short)1), (link.UsedAt, link.PasswordTryCount));
        var alert = Assert.Single(tools.EmailRequests.SavedRequests);
        Assert.Equal((EmailRequestType.TwoFactorDeactivation, (Guid?)account.Id), (alert.Type, alert.UserId));
        Assert.Single(tools.SecurityEventRepository.SavedSecurityEvents, securityEvent =>
            securityEvent.Type == SecurityEventType.TwoFactorDeactivation && securityEvent.Result == SecurityEventResult.Success
            && securityEvent.UserId == account.Id && Equals(securityEvent.IpAddress, IpAddress));
    }

    // Un mot de passe accentué tapé sous sa forme décomposée part chez Keycloak sous sa forme composée, celle qu'envoient les
    // pages de Keycloak avec le thème WalletFlow : le bon mot de passe est reconnu.
    [Fact]
    public async Task DecomposedPasswordIsCheckedComposed()
    {
        keycloakAccount.Password = "Caf\u00e9-Mot-De-Passe-1";

        var result = await TryAsync("Cafe\u0301-Mot-De-Passe-1");

        Assert.IsType<TwoFactorSupportLinkResult.Deactivated>(result);
    }

    // Un mauvais mot de passe compte un essai, ne change rien chez Keycloak, et note l'échec au journal.
    [Fact]
    public async Task WrongPasswordCountsATryAndChangesNothing()
    {
        var result = await TryAsync(WrongPassword);

        Assert.IsType<TwoFactorSupportLinkResult.WrongPassword>(result);
        Assert.Equal(((short)1, (DateTime?)null), (link.PasswordTryCount, link.UsedAt));
        Assert.True(keycloakAccount.IsTwoFactorEnabled);
        Assert.Empty(tools.Keycloak.TwoFactorRemoved);
        Assert.Empty(tools.EmailRequests.SavedRequests);
        Assert.Equal(1, tools.CountSecurityEvents(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Failure));
    }

    // Le 5e mauvais mot de passe annule le lien : même le bon ne passe plus, et Keycloak ne vérifie plus rien.
    [Fact]
    public async Task FifthWrongPasswordCancelsTheLink()
    {
        for (var tryNumber = 1; tryNumber <= 4; tryNumber++)
        {
            Assert.IsType<TwoFactorSupportLinkResult.WrongPassword>(await TryAsync(WrongPassword));
        }

        var fifth = await TryAsync(WrongPassword);
        var checksBefore = tools.Keycloak.PasswordChecks.Count;
        var afterwards = await TryAsync(KeycloakPassword);

        Assert.IsType<TwoFactorSupportLinkResult.LinkCancelled>(fifth);
        Assert.IsType<TwoFactorSupportLinkResult.LinkNoLongerValid>(afterwards);
        Assert.Equal(checksBefore, tools.Keycloak.PasswordChecks.Count);
        Assert.True(keycloakAccount.IsTwoFactorEnabled);
    }

    // Le bon mot de passe au 5e essai passe encore.
    [Fact]
    public async Task RightPasswordOnTheFifthTryStillWorks()
    {
        for (var tryNumber = 1; tryNumber <= 4; tryNumber++)
        {
            await TryAsync(WrongPassword);
        }

        Assert.IsType<TwoFactorSupportLinkResult.Deactivated>(await TryAsync(KeycloakPassword));
        Assert.False(keycloakAccount.IsTwoFactorEnabled);
    }

    // Un mot de passe changé chez Keycloak il y a moins de 7 jours, ou dont Keycloak ne donne pas la date, arrête le lien sans
    // compter d'essai ni vérifier le mot de passe. 7 jours pile suffisent.
    [Fact]
    public async Task RecentOrUnknownPasswordChangeStopsTheLinkWithoutATry()
    {
        keycloakAccount.PasswordSetAt = tools.Now - TwoFactorAuthenticationRules.MinimumPasswordAgeForSupportLink + TimeSpan.FromSeconds(1);
        var recent = await TryAsync(KeycloakPassword);
        keycloakAccount.PasswordSetAt = null;
        var unknown = await TryAsync(KeycloakPassword);

        Assert.IsType<TwoFactorSupportLinkResult.PasswordChangedRecently>(recent);
        Assert.IsType<TwoFactorSupportLinkResult.PasswordChangedRecently>(unknown);
        Assert.Equal(0, link.PasswordTryCount);
        Assert.Empty(tools.Keycloak.PasswordChecks);

        keycloakAccount.PasswordSetAt = tools.Now - TwoFactorAuthenticationRules.MinimumPasswordAgeForSupportLink;
        Assert.IsType<TwoFactorSupportLinkResult.Deactivated>(await TryAsync(KeycloakPassword));
    }

    // Un lien qui ne marche plus est refusé sans essai ni vérification : inconnu, expiré, déjà utilisé, d'un compte dont la double
    // authentification est déjà retirée chez Keycloak, ou dont le compte Keycloak n'existe plus.
    [Theory]
    [InlineData("inconnu")]
    [InlineData("expiré")]
    [InlineData("utilisé")]
    [InlineData("sans double authentification")]
    [InlineData("compte Keycloak effacé")]
    public async Task LinkThatNoLongerWorksIsRefusedWithoutATry(string situation)
    {
        var token = linkToken;
        switch (situation)
        {
            case "inconnu":
                token = "lien-inconnu";
                break;
            case "expiré":
                tools.Clock.Advance(TimeSpan.FromHours(24));
                break;
            case "utilisé":
                link.MarkAsUsed(tools.Now);
                break;
            case "sans double authentification":
                keycloakAccount.IsTwoFactorEnabled = false;
                break;
            case "compte Keycloak effacé":
                await tools.Keycloak.DeleteAsync(account.KeycloakSubject);
                break;
        }

        var result = await TryAsync(KeycloakPassword, token);

        Assert.IsType<TwoFactorSupportLinkResult.LinkNoLongerValid>(result);
        Assert.Equal(0, link.PasswordTryCount);
        Assert.Empty(tools.Keycloak.PasswordChecks);
        Assert.Empty(tools.Keycloak.TwoFactorRemoved);
    }

    // Deux autres requêtes comptent leur essai sur le même lien au même instant : celui-ci compte après elles, et aucun ne se perd.
    [Fact]
    public async Task SimultaneousTriesAreCountedOneAfterTheOther()
    {
        tools.AccountRepository.SupportLinkTryConflicts = 2;

        var result = await TryAsync(WrongPassword);

        Assert.IsType<TwoFactorSupportLinkResult.WrongPassword>(result);
        Assert.Equal(3, link.PasswordTryCount);
    }

    // Une autre requête prend le 5e essai juste avant celui-ci : relu, le lien n'a plus d'essai, et le mot de passe n'est pas
    // vérifié. Un voleur ne passe jamais 5 essais, même avec des requêtes simultanées.
    [Fact]
    public async Task TryAfterTheFifthTakenByAnotherRequestIsRefused()
    {
        for (var tryNumber = 1; tryNumber <= 4; tryNumber++)
        {
            link.CountPasswordTry();
        }

        tools.AccountRepository.SupportLinkTryConflicts = 1;

        var result = await TryAsync(KeycloakPassword);

        Assert.IsType<TwoFactorSupportLinkResult.LinkNoLongerValid>(result);
        Assert.Equal(5, link.PasswordTryCount);
        Assert.Empty(tools.Keycloak.PasswordChecks);
        Assert.True(keycloakAccount.IsTwoFactorEnabled);
    }

    // Une autre requête utilise le même lien juste avant l'enregistrement : ce passage relit le lien, déjà utilisé, et n'ajoute ni
    // seconde alerte ni second événement. La double authentification reste retirée chez Keycloak.
    [Fact]
    public async Task LinkUsedElsewhereMeanwhileIsNotUsedTwice()
    {
        tools.AccountRepository.UseLinkBeforeSave = true;

        var result = await TryAsync(KeycloakPassword);

        Assert.IsType<TwoFactorSupportLinkResult.Deactivated>(result);
        Assert.NotNull(link.UsedAt);
        Assert.Empty(tools.EmailRequests.SavedRequests);
        Assert.Equal(0, tools.CountSecurityEvents(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Success));
        Assert.False(keycloakAccount.IsTwoFactorEnabled);
    }

    // Une autre requête change le compte au moment où le lien sert : le passage recommence, et le lien ne sert qu'une fois, avec
    // une seule alerte.
    [Fact]
    public async Task AccountChangedMeanwhileReplaysTheUseOnce()
    {
        tools.AccountRepository.LinkUseConflicts = 1;

        var result = await TryAsync(KeycloakPassword);

        Assert.IsType<TwoFactorSupportLinkResult.Deactivated>(result);
        Assert.Single(tools.EmailRequests.SavedRequests);
        Assert.Equal(1, tools.CountSecurityEvents(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Success));
    }

    // Keycloak en panne : l'erreur remonte (503 par l'API), sans compter d'essai.
    [Fact]
    public async Task KeycloakDownCountsNoTry()
    {
        tools.Keycloak.IsDown = true;

        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => TryAsync(KeycloakPassword));

        Assert.Equal(0, link.PasswordTryCount);
    }
}
