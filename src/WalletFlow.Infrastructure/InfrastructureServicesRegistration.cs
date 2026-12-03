using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WalletFlow.Application.AccountSettings;
using WalletFlow.Application.Administration;
using WalletFlow.Application.Suggestions;
using WalletFlow.Application.Support;
using WalletFlow.Application.BankConnections;
using WalletFlow.Application.Categories;
using WalletFlow.Application.DataExport;
using WalletFlow.Application.Emails;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Notifications;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.Transactions;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Application.Devices;
using WalletFlow.Infrastructure.BankData;
using WalletFlow.Infrastructure.Emails;
using WalletFlow.Infrastructure.Identity;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Persistence.Repositories;
using WalletFlow.Infrastructure.Persistence.Waiting;
using WalletFlow.Infrastructure.Security;

namespace WalletFlow.Infrastructure;

// Enregistre les services de la couche Infrastructure dans l'injection de dépendances.
public static class InfrastructureServicesRegistration
{
    // Branche EF Core sur la base PostgreSQL désignée par la chaîne de connexion.
    public static IServiceCollection AddWalletFlowDatabase(
        this IServiceCollection services,
        string connectionString)
    {
        services.AddDbContext<WalletFlowDatabaseContext>(options =>
        {
            options.UseNpgsql(connectionString);
        });

        services.AddScoped<IDatabaseUnitOfWork, EntityFrameworkDatabaseUnitOfWork>();
        services.AddScoped<IDatabaseHealth, DatabaseHealth>();
        services.AddScoped<IUserAccountRepository, UserAccountRepository>();
        services.AddScoped<IDeviceRepository, DeviceRepository>();
        services.AddScoped<ISecurityEventRepository, SecurityEventRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IBankConnectionRepository, BankConnectionRepository>();
        services.AddScoped<ITransactionRepository, TransactionRepository>();
        services.AddScoped<ISuggestionRepository, SuggestionRepository>();
        services.AddScoped<IResourceOwnershipRepository, ResourceOwnershipRepository>();
        services.AddScoped<IEmailRequestRepository, EmailRequestRepository>();
        services.AddScoped<IAlertRepository, AlertRepository>();
        services.AddScoped<ISupportRequestRepository, SupportRequestRepository>();
        services.AddScoped<IAdministrationRepository, AdministrationRepository>();
        services.AddScoped<IDataExportRepository, DataExportRepository>();

        // Ce qui attendait en mémoire vit en base, pour toutes les instances de l'API : autorisations bancaires commencées, et essais
        // comptés par les limites (SS §6 et §7).
        services.AddScoped<IBankAuthorizationStore, DatabaseBankAuthorizationStore>();
        services.AddScoped<IAttemptCounter, DatabaseAttemptCounter>();

        return services;
    }

    // Ajoute la création des jetons des liens envoyés par e-mail (le lien du support).
    public static IServiceCollection AddWalletFlowSecurityTools(this IServiceCollection services)
    {
        services.AddSingleton<ISecureTokenGenerator, RandomSecureTokenGenerator>();

        return services;
    }

    // Ajoute le réveil de la tâche de fond des e-mails : la file elle-même est gardée en base (voir AddWalletFlowDatabase).
    public static IServiceCollection AddEmailQueue(this IServiceCollection services)
    {
        services.AddSingleton<EmailRequestWakeUp>();

        return services;
    }

    // Ajoute le texte en français des e-mails envoyés aux utilisateurs, quel que soit le moyen de les envoyer.
    public static IServiceCollection AddEmailTexts(this IServiceCollection services)
    {
        services.AddSingleton<ITwoFactorLinkEmails, FrenchTwoFactorLinkEmails>();
        services.AddSingleton<IAccountChangeEmails, FrenchAccountChangeEmails>();
        services.AddSingleton<ISecurityAlertEmails, FrenchSecurityAlertEmails>();
        services.AddSingleton<ISupportEmails, FrenchSupportEmails>();
        services.AddSingleton<IAlertEmails, FrenchAlertEmails>();
        return services;
    }

    // Écrit les e-mails dans un dossier local, au lieu de les envoyer (développement seulement).
    public static IServiceCollection AddLocalFolderEmails(
        this IServiceCollection services,
        string folderPath)
    {
        services.AddSingleton<IEmailSender>(serviceProvider =>
            new LocalFolderEmailSender(folderPath, serviceProvider.GetRequiredService<TimeProvider>()));

        return services;
    }

    // Hors du développement : les e-mails partent par le serveur SMTP du prestataire (SS §9).
    public static IServiceCollection AddSmtpEmails(this IServiceCollection services, SmtpServerSettings server)
    {
        services.AddSingleton<IEmailSender>(serviceProvider =>
            new SmtpEmailSender(server, serviceProvider.GetRequiredService<ILogger<SmtpEmailSender>>()));

        return services;
    }

    // Hors du développement, sans réglages SMTP : l'API refuse de démarrer avec lui (voir Program.cs).
    public static IServiceCollection AddEmailSenderNotConfigured(this IServiceCollection services)
    {
        services.AddSingleton<IEmailSender, EmailSenderNotConfigured>();

        return services;
    }

    // Branche le prestataire bancaire Enable Banking, avec l'identifiant de l'application WalletFlow et sa clé privée (SS §7).
    // La clé est lue tout de suite, une première fois : une clé illisible fait refuser le démarrage de l'API, au lieu d'échouer
    // plus tard. Le signataire gardé, lui, date ses jetons avec l'horloge de l'application, comme tout le reste.
    public static IServiceCollection AddEnableBanking(
        this IServiceCollection services,
        string applicationId,
        string privateKeyPem)
    {
        using (new EnableBankingTokenSigner(applicationId, privateKeyPem, TimeProvider.System))
        {
        }

        var httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            BaseAddress = EnableBankingClient.ApiAddress,
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = EnableBankingClient.MaximumResponseBytes
        };

        services.AddSingleton(serviceProvider => new EnableBankingTokenSigner(
            applicationId,
            privateKeyPem,
            serviceProvider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IBankDataProvider>(serviceProvider => new EnableBankingClient(
            httpClient,
            serviceProvider.GetRequiredService<EnableBankingTokenSigner>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            serviceProvider.GetRequiredService<ILogger<EnableBankingClient>>()));

        return services;
    }

    // En développement, tant qu'Enable Banking n'est pas configuré : les routes des banques répondent 503.
    public static IServiceCollection AddBankProviderNotConfigured(this IServiceCollection services)
    {
        services.AddSingleton<IBankDataProvider, BankProviderNotConfigured>();

        return services;
    }

    // Les comptes de Keycloak, par son API d'administration et le compte de service de l'API (stratégie §5.6 et §5.7). Chaque
    // appel attend 15 secondes au plus : une tâche de fond ou une requête ne reste pas bloquée par un Keycloak lent.
    public static IServiceCollection AddKeycloakAccounts(this IServiceCollection services, string issuer, string clientId, string clientSecret)
    {
        var httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = KeycloakAdministrationClient.MaximumResponseBytes
        };

        services.AddSingleton<IKeycloakAccounts>(serviceProvider => new KeycloakAdministrationClient(
            httpClient,
            issuer,
            clientId,
            clientSecret,
            serviceProvider.GetRequiredService<TimeProvider>(),
            serviceProvider.GetRequiredService<ILogger<KeycloakAdministrationClient>>()));

        return services;
    }

    // Sans le secret du client de l'API : chaque appel à Keycloak est refusé (voir KeycloakAccountsNotConfigured).
    public static IServiceCollection AddKeycloakAccountsNotConfigured(this IServiceCollection services)
    {
        services.AddSingleton<IKeycloakAccounts, KeycloakAccountsNotConfigured>();

        return services;
    }

}
