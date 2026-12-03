using WalletFlow.Application.DataExport;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Application.AccountServicesWithFakeTools;

namespace WalletFlow.Tests.Application;

// Vérifie le téléchargement des données (GR Compte, SS §2, §6 et §11), avec de faux outils et la vraie limite en mémoire : une
// connexion récente à Keycloak avant toute lecture, 3 essais par heure, le journal, et la double authentification lue chez
// Keycloak.
public class DataExportServiceTests
{
    private readonly AccountServicesWithFakeTools tools = new AccountServicesWithFakeTools();
    private readonly FakeDataExportRepository exportRepository = new FakeDataExportRepository();
    private readonly FakeAttemptCounter limiter;

    public DataExportServiceTests()
    {
        limiter = new FakeAttemptCounter(tools.Clock);
    }

    // Demande le fichier, avec une connexion à Keycloak de ce moment (il y a 10 secondes par défaut).
    private async Task<DataExportResult> ExportAsync(Guid userId, DateTime? loggedInAt = null)
    {
        return await AccountSettingsServices.CreateDataExport(tools, exportRepository, limiter).ExportAsync(new DataExportAttempt
        {
            UserId = userId,
            KeycloakLoginAt = loggedInAt ?? tools.Now.AddSeconds(-10),
            IpAddress = IpAddress
        });
    }

    // Les événements du journal pour le téléchargement des données.
    private List<SecurityEvent> ExportEvents()
    {
        return tools.SecurityEventRepository.SavedSecurityEvents.Where(securityEvent => securityEvent.Type == SecurityEventType.DataExport).ToList();
    }

    // Une connexion récente donne les données du compte, lues après coup, avec l'état de la double authentification de Keycloak,
    // et le téléchargement est noté au journal.
    [Fact]
    public async Task RecentLoginGivesTheDataOfTheAccountAndIsJournaled()
    {
        var account = tools.AddAccount();
        tools.Keycloak.Get(account.KeycloakSubject)!.IsTwoFactorEnabled = true;
        var data = exportRepository.SaveDataFor(account.Id, AccountEmail);
        exportRepository.SaveDataFor(Guid.NewGuid(), "autre@exemple.test");

        var result = await ExportAsync(account.Id);

        var exported = Assert.IsType<DataExportResult.Exported>(result);
        Assert.Same(data.Transactions, exported.Data.Transactions);
        Assert.Equal((AccountEmail, true), (exported.Data.Profile.Email, exported.Data.Profile.IsTwoFactorEnabled));
        Assert.Equal(tools.Now, exported.ExportedAt);
        Assert.Equal(new List<Guid> { account.Id }, exportRepository.ReadUserIds);
        var journaled = Assert.Single(ExportEvents());
        Assert.Equal((SecurityEventResult.Success, (Guid?)account.Id, IpAddress), (journaled.Result, journaled.UserId, journaled.IpAddress));
    }

    // Une connexion de plus de 5 minutes ne lit rien et ne note rien : l'utilisateur doit se reconnecter.
    [Fact]
    public async Task OldLoginReadsNothing()
    {
        var account = tools.AddAccount();
        exportRepository.SaveDataFor(account.Id, AccountEmail);

        var result = await ExportAsync(account.Id, tools.Now - RecentLoginRules.MaximumAge - TimeSpan.FromSeconds(1));

        Assert.IsType<DataExportResult.ReauthenticationRequired>(result);
        Assert.Empty(exportRepository.ReadUserIds);
        Assert.Empty(ExportEvents());
    }

    // Keycloak en panne : rien n'est noté ni lu, la requête finit en 503 (KeycloakUnavailableException).
    [Fact]
    public async Task KeycloakDownReadsAndJournalsNothing()
    {
        var account = tools.AddAccount();
        exportRepository.SaveDataFor(account.Id, AccountEmail);
        tools.Keycloak.IsDown = true;

        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => ExportAsync(account.Id));

        Assert.Empty(exportRepository.ReadUserIds);
        Assert.Empty(ExportEvents());
    }

    // SS §6 : chaque essai compte, bon ou non : le quatrième de l'heure est refusé sans rien lire, puis un essai repasse une heure
    // plus tard.
    [Fact]
    public async Task EveryTryCountsInTheLimitOfThreePerHour()
    {
        var account = tools.AddAccount();
        exportRepository.SaveDataFor(account.Id, AccountEmail);
        var oldLogin = tools.Now - RecentLoginRules.MaximumAge - TimeSpan.FromSeconds(1);

        Assert.IsType<DataExportResult.ReauthenticationRequired>(await ExportAsync(account.Id, oldLogin));
        Assert.IsType<DataExportResult.ReauthenticationRequired>(await ExportAsync(account.Id, oldLogin));
        Assert.IsType<DataExportResult.Exported>(await ExportAsync(account.Id));
        var fourth = await ExportAsync(account.Id);
        tools.Clock.Advance(TimeSpan.FromHours(1));
        var anHourLater = await ExportAsync(account.Id);

        Assert.IsType<DataExportResult.TooManyExports>(fourth);
        Assert.IsType<DataExportResult.Exported>(anHourLater);
        Assert.Equal(2, exportRepository.ReadUserIds.Count);
    }

    // Un compte inconnu, ou effacé chez Keycloak, n'a pas de données à donner, et rien n'est noté.
    [Fact]
    public async Task ErasedAccountHasNoDataToGive()
    {
        var unknown = await ExportAsync(Guid.NewGuid());
        var account = tools.AddAccount();
        exportRepository.SaveDataFor(account.Id, AccountEmail);
        await tools.Keycloak.DeleteAsync(account.KeycloakSubject);
        var erasedAtKeycloak = await ExportAsync(account.Id);

        Assert.IsType<DataExportResult.AccountGone>(unknown);
        Assert.IsType<DataExportResult.AccountGone>(erasedAtKeycloak);
        Assert.Empty(exportRepository.ReadUserIds);
        Assert.Empty(ExportEvents());
    }
}
