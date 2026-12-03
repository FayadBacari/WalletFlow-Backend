using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Api;

// Vérifie la tâche quotidienne qui efface chez Keycloak les inscriptions non confirmées (GR Auth).
public class UnconfirmedAccountsCleanupBackgroundServiceTests
{
    private readonly FakeTimeProvider clock = new FakeTimeProvider();
    private readonly FakeKeycloakAccounts keycloak = new FakeKeycloakAccounts();

    // Crée la tâche à tester, branchée sur ce faux Keycloak.
    private UnconfirmedAccountsCleanupBackgroundService CreateCleanupTask(ILogger<UnconfirmedAccountsCleanupBackgroundService>? logger = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKeycloakAccounts>(keycloak);
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<UnconfirmedAccountsCleanupService>();
        var serviceProvider = services.BuildServiceProvider();

        return new UnconfirmedAccountsCleanupBackgroundService(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new FakeBackgroundTaskLocks(),
            clock,
            new BackgroundTaskHealth(),
            logger ?? NullLogger<UnconfirmedAccountsCleanupBackgroundService>.Instance);
    }

    // Ajoute au faux Keycloak une inscription non confirmée depuis 30 heures, et rend son identifiant.
    private Guid AddExpiredSignup()
    {
        return keycloak.Add(Guid.NewGuid(), "inscription@exemple.test", isEmailConfirmed: false, createdAt: clock.GetUtcNow().UtcDateTime.AddHours(-30)).Subject;
    }

    // Un passage efface chez Keycloak l'inscription dont le lien a expiré.
    [Fact]
    public async Task OnePassErasesTheExpiredSignups()
    {
        var signup = AddExpiredSignup();

        await CreateCleanupTask().RunPassAsync();

        Assert.Equal([signup], keycloak.Deleted);
    }

    // Keycloak en panne : la panne est notée en avertissement, sans arrêter l'API, et le passage suivant efface l'inscription.
    [Fact]
    public async Task KeycloakDownIsWrittenThenTheNextPassErases()
    {
        var signup = AddExpiredSignup();
        keycloak.IsDown = true;
        var loggerProvider = new MemoryLoggerProvider();
        using var loggerFactory = new LoggerFactory(new ILoggerProvider[] { loggerProvider });
        var cleanupTask = CreateCleanupTask(new Logger<UnconfirmedAccountsCleanupBackgroundService>(loggerFactory));

        await cleanupTask.RunPassAsync();
        keycloak.IsDown = false;
        await cleanupTask.RunPassAsync();

        Assert.Contains(loggerProvider.Messages, message =>
            message.StartsWith("Warning", StringComparison.Ordinal) && message.Contains("Keycloak ne répond pas"));
        Assert.Equal([signup], keycloak.Deleted);
    }

    // La tâche tourne une fois par jour : le test ne peut pas attendre un jour pour le vérifier.
    [Fact]
    public void CleanupTaskRunsOncePerDay()
    {
        Assert.Equal(TimeSpan.FromDays(1), UnconfirmedAccountsCleanupBackgroundService.CleanupInterval);
    }

    // La tâche est bien lancée avec l'API, dès son démarrage.
    [Fact]
    public async Task CleanupTaskRunsWhenTheApiStarts()
    {
        using var api = new ApiFactoryWithFakes();
        var signup = api.Keycloak.Add(Guid.NewGuid(), "inscription@exemple.test", isEmailConfirmed: false, createdAt: api.Clock.GetUtcNow().UtcDateTime.AddHours(-30)).Subject;
        api.CreateClient();

        for (var checkNumber = 1; checkNumber <= 100 && api.Keycloak.Deleted.IsEmpty; checkNumber++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        Assert.Equal([signup], api.Keycloak.Deleted);
    }
}
