using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Application.Emails;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Api;

// Vérifie la tâche des alertes de code de secours (GR Notifications) : d'où chaque passage relit les connexions chez Keycloak.
public class BackupCodeAlertsBackgroundServiceTests
{
    // Le premier passage relit les 7 derniers jours ; chaque passage suivant relit depuis le début du dernier passage réussi,
    // moins une minute. Un passage en panne ne fait pas avancer ce moment : le suivant relit tout ce qu'il a manqué.
    [Fact]
    public async Task EachPassReadsFromTheLastSucceededPass()
    {
        var clock = new FakeTimeProvider();
        var keycloak = new FakeKeycloakAccounts();
        var task = CreateTask(clock, keycloak);
        var start = clock.GetUtcNow().UtcDateTime;

        await task.RunPassAsync();
        clock.Advance(TimeSpan.FromMinutes(5));
        await task.RunPassAsync();
        clock.Advance(TimeSpan.FromMinutes(5));
        keycloak.IsDown = true;
        await task.RunPassAsync();
        clock.Advance(TimeSpan.FromMinutes(5));
        keycloak.IsDown = false;
        await task.RunPassAsync();

        Assert.Equal(
            [start.AddDays(-7), start.AddMinutes(-1), start.AddMinutes(4), start.AddMinutes(4)],
            keycloak.RecoveryCodeReads.ToList());
    }

    // Après 6 jours de panne de Keycloak, le passage relit encore depuis le dernier passage réussi ; après 8 jours, il ne remonte
    // que 7 jours en arrière.
    [Fact]
    public async Task NoPassReadsMoreThanSevenDaysBack()
    {
        var clock = new FakeTimeProvider();
        var keycloak = new FakeKeycloakAccounts();
        var task = CreateTask(clock, keycloak);
        var start = clock.GetUtcNow().UtcDateTime;

        await task.RunPassAsync();
        keycloak.IsDown = true;
        clock.Advance(TimeSpan.FromDays(6));
        await task.RunPassAsync();
        keycloak.IsDown = false;
        await task.RunPassAsync();
        keycloak.IsDown = true;
        clock.Advance(TimeSpan.FromDays(8));
        await task.RunPassAsync();
        keycloak.IsDown = false;
        await task.RunPassAsync();

        Assert.Equal(
            [start.AddDays(-7), start.AddMinutes(-1), start.AddMinutes(-1), start.AddDays(7), start.AddDays(7)],
            keycloak.RecoveryCodeReads.ToList());
    }

    // Crée la tâche, branchée sur ce faux Keycloak et des fausses bases vides.
    private static BackupCodeAlertsBackgroundService CreateTask(FakeTimeProvider clock, FakeKeycloakAccounts keycloak)
    {
        var accounts = new FakeUserAccountRepository();
        var emailRequests = new FakeEmailRequestRepository();
        var services = new ServiceCollection();
        services.AddSingleton<IKeycloakAccounts>(keycloak);
        services.AddSingleton<IUserAccountRepository>(accounts);
        services.AddSingleton<IEmailRequestRepository>(emailRequests);
        services.AddSingleton<IDatabaseUnitOfWork>(new FakeDatabaseUnitOfWork(accounts, emailRequests));
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<DatabaseChangesSavingService>();
        services.AddScoped<BackupCodeAlertService>();
        var serviceProvider = services.BuildServiceProvider();

        return new BackupCodeAlertsBackgroundService(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new FakeBackgroundTaskLocks(),
            clock,
            new BackgroundTaskHealth(),
            NullLogger<BackupCodeAlertsBackgroundService>.Instance);
    }
}
