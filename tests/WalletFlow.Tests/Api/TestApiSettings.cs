using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Api.Configuration;
using WalletFlow.Api.Filters;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Security;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Api;

// Réglages communs à toute API lancée par les tests, pour qu'elle se comporte de la même façon sur toutes les machines.
// L'environnement « Testing » ne lit ni les user-secrets ni appsettings.Development.json.
public static class TestApiSettings
{
    public const string EnvironmentName = "Testing";
    public const string WebsiteAddress = "https://walletflow.test";
    public const string AllowedHosts = "localhost;127.0.0.1;walletflow.test";
    public const string BankApplicationId = "application-enable-banking-des-tests";

    // Nom du réglage d'ASP.NET Core qui active ou non la relecture des fichiers appsettings quand ils changent.
    public const string HostReloadSettingName = "hostBuilder:reloadConfigOnChange";

    // Une clé RSA jetable pour la configuration d'Enable Banking : écrite une fois par lancement des tests, effacée à la fin.
    // Les tests remplacent le prestataire : aucune requête n'est jamais signée avec elle.
    private static readonly Lazy<string> ThrowawayBankKeyPath = new Lazy<string>(WriteThrowawayBankKey);

    // Donne à l'API tous ses réglages obligatoires. La base indiquée ici n'est jamais contactée : une fabrique la remplace si besoin.
    public static void Apply(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);

        // Une API surveille ses fichiers appsettings pour les relire quand ils changent. Sous Linux, chaque surveillance compte
        // dans une limite de 128 par utilisateur : au-delà, les API suivantes ne démarrent plus, ce qui a fait échouer la CI
        // de l'étape 10. Les tests ne changent jamais ces fichiers : la surveillance ne leur sert à rien.
        builder.UseSetting(HostReloadSettingName, "false");

        builder.UseSetting("ConnectionStrings:WalletFlowDatabase", "Host=localhost;Database=base_jamais_contactee");
        builder.UseSetting("PublicWebsiteAddress", WebsiteAddress);
        // Les noms sous lesquels les tests appellent l'API : le serveur de test, le vrai serveur Kestrel, et le site des tests.
        builder.UseSetting("AllowedHosts", AllowedHosts);
        builder.UseSetting("EnableBanking:ApplicationId", BankApplicationId);
        builder.UseSetting("EnableBanking:PrivateKeyPath", ThrowawayBankKeyPath.Value);

        // Le dossier sert seulement à démarrer en mode développement : les tests remplacent l'envoi des e-mails.
        builder.UseSetting("LocalEmailsFolder", "dossier-jamais-utilise");

        builder.ConfigureTestServices(services =>
        {
            // Aucun test n'envoie de vrai e-mail : sans réseau, un test ne dépend jamais d'un service extérieur.
            services.AddSingleton<IEmailSender>(new FakeEmailSender());

            // La mise à jour des soldes, le calcul des suggestions, les alertes et la suppression des comptes en arrière-plan ne
            // tournent pas pendant les tests : sur la base de test, ils toucheraient les comptes
            // de la base locale, et sur les fausses bases, ils écriraient au milieu d'un test. Leurs tests les créent eux-mêmes.
            RemoveBackgroundTask(services, typeof(BankBalancesBackgroundService));
            RemoveBackgroundTask(services, typeof(SuggestionsBackgroundService));
            RemoveBackgroundTask(services, typeof(AlertsBackgroundService));
            RemoveBackgroundTask(services, typeof(AccountDeletionBackgroundService));

            // Les tâches qui restent prennent des verrous toujours libres : les tests lancent plusieurs API à la fois sur la même
            // base, et chacune envoie ses e-mails sans attendre les autres. Les vrais verrous ont leurs propres tests.
            ReplaceBackgroundTaskLocks(services);
        });
    }

    // Remplace les verrous des tâches de fond. Program.cs doit les brancher : sans eux, aucune tâche ne démarrerait, et aucun autre
    // test ne le verrait.
    private static void ReplaceBackgroundTaskLocks(IServiceCollection services)
    {
        var locks = services.FirstOrDefault(service => service.ServiceType == typeof(IBackgroundTaskLocks))
            ?? throw new InvalidOperationException("Program.cs ne branche plus les verrous des tâches de fond.");

        services.Remove(locks);
        services.AddSingleton<IBackgroundTaskLocks>(new FakeBackgroundTaskLocks());
    }

    // Retire cette tâche de fond des services de l'API. Elle doit y être : une tâche que Program.cs ne branche plus ne tournerait
    // jamais, et aucun autre test ne le verrait, puisque toutes les API des tests la retirent.
    private static void RemoveBackgroundTask(IServiceCollection services, Type backgroundTaskType)
    {
        var backgroundTask = services.FirstOrDefault(service => service.ImplementationType == backgroundTaskType)
            ?? throw new InvalidOperationException("Program.cs ne branche plus la tâche de fond " + backgroundTaskType.Name + ".");

        services.Remove(backgroundTask);
    }

    // Écrit la clé jetable dans le dossier temporaire, et la fait effacer quand les tests se terminent.
    private static string WriteThrowawayBankKey()
    {
        using var key = RSA.Create(2048);
        var path = Path.Combine(Path.GetTempPath(), "walletflow-tests-cle-jetable-" + Guid.NewGuid().ToString("N") + ".pem");
        File.WriteAllText(path, key.ExportPkcs8PrivateKeyPem());
        AppDomain.CurrentDomain.ProcessExit += (sender, arguments) => File.Delete(path);

        return path;
    }
}
