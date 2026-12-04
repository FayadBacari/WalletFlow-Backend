using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Application.AccountServicesWithFakeTools;

namespace WalletFlow.Tests.Application;

// Vérifie le retrait d'une passkey d'un compte Keycloak (GR Auth, décisions du 4 décembre 2026), avec de faux outils : une
// connexion récente, une passkey de ce compte seulement, et le journal qui note le retrait avec l'adresse IP.
public class KeycloakPasskeyServiceTests
{
    private readonly AccountServicesWithFakeTools tools = new AccountServicesWithFakeTools();
    private readonly User account;
    private readonly FakeKeycloakAccounts.FakeAccount keycloakAccount;
    private readonly KeycloakPasskey passkey;

    // Un compte qui a une passkey chez Keycloak.
    public KeycloakPasskeyServiceTests()
    {
        account = tools.AddAccount();
        keycloakAccount = tools.Keycloak.Get(account.KeycloakSubject)!;
        passkey = new KeycloakPasskey { Id = Guid.NewGuid(), Label = "iPhone", CreatedAt = tools.Now.AddDays(-10) };
        keycloakAccount.Passkeys[passkey.Id] = passkey;
    }

    private KeycloakPasskeyService CreateService()
    {
        return new KeycloakPasskeyService(tools.Keycloak, tools.AccountRepository, tools.CreateSecurityJournal(), tools.Clock);
    }

    // Les retraits de passkey notés au journal.
    private List<SecurityEvent> Removals()
    {
        return tools.SecurityEventRepository.SavedSecurityEvents.Where(row => row.Type == SecurityEventType.PasskeyRemoval).ToList();
    }

    // Une connexion de moins de 5 minutes retire la passkey, et le journal le note avec le compte et l'adresse IP.
    [Fact]
    public async Task RecentLoginRemovesThePasskeyAndJournalsIt()
    {
        var result = await CreateService().RemoveAsync(account.Id, passkey.Id, tools.Now.AddMinutes(-4), IpAddress);

        Assert.IsType<KeycloakPasskeyRemovalResult.Removed>(result);
        Assert.Empty(keycloakAccount.Passkeys);
        var removal = Assert.Single(Removals());
        Assert.Equal((SecurityEventResult.Success, (Guid?)account.Id, IpAddress), (removal.Result, removal.UserId, removal.IpAddress));
    }

    // Une connexion de plus de 5 minutes ne retire rien, et Keycloak n'est même pas appelé.
    [Fact]
    public async Task OldLoginRemovesNothing()
    {
        tools.Keycloak.IsDown = true;

        var result = await CreateService().RemoveAsync(account.Id, passkey.Id, tools.Now.AddMinutes(-6), IpAddress);

        Assert.IsType<KeycloakPasskeyRemovalResult.ReauthenticationRequired>(result);
        Assert.Single(keycloakAccount.Passkeys);
        Assert.Empty(Removals());
    }

    // Une passkey inconnue, ou d'un autre compte, donne NotFound, sans rien retirer ni noter.
    [Fact]
    public async Task PasskeyOfAnotherAccountIsNotFound()
    {
        var other = tools.AddAccount("autre@exemple.test");
        var service = CreateService();

        Assert.IsType<KeycloakPasskeyRemovalResult.NotFound>(await service.RemoveAsync(other.Id, passkey.Id, tools.Now, IpAddress));
        Assert.IsType<KeycloakPasskeyRemovalResult.NotFound>(await service.RemoveAsync(account.Id, Guid.NewGuid(), tools.Now, IpAddress));
        Assert.Single(keycloakAccount.Passkeys);
        Assert.Empty(Removals());
    }

    // Un compte qui n'existe plus dans la base n'a rien à lister ni à retirer.
    [Fact]
    public async Task VanishedAccountGetsNothing()
    {
        var service = CreateService();

        Assert.Null(await service.ListAsync(Guid.NewGuid()));
        Assert.IsType<KeycloakPasskeyRemovalResult.AccountGone>(await service.RemoveAsync(Guid.NewGuid(), passkey.Id, tools.Now, IpAddress));
        Assert.Equal([passkey.Id], (await service.ListAsync(account.Id))!.Select(listed => listed.Id).ToList());
    }

    // Keycloak en panne : le retrait lève l'exception de la panne, sans rien noter.
    [Fact]
    public async Task KeycloakOutageRemovesNothing()
    {
        tools.Keycloak.IsDown = true;

        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => CreateService().RemoveAsync(account.Id, passkey.Id, tools.Now, IpAddress));
        Assert.Empty(Removals());
    }
}
