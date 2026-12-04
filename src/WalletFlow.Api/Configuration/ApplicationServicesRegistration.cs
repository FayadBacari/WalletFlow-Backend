using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Api.Filters;
using WalletFlow.Application.AccountDeletion;
using WalletFlow.Application.AccountSettings;
using WalletFlow.Application.Administration;
using WalletFlow.Application.BankConnections;
using WalletFlow.Application.Categories;
using WalletFlow.Application.Charts;
using WalletFlow.Application.DataExport;
using WalletFlow.Application.Emails;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Notifications;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.Suggestions;
using WalletFlow.Application.Support;
using WalletFlow.Application.Transactions;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Application.Devices;

namespace WalletFlow.Api.Configuration;

// Enregistre les cas d'utilisation de la couche Application et les tâches de fond de l'API, rangés par domaine. Chaque cas
// d'utilisation vit le temps d'une requête : il reçoit l'accès à la base de cette requête. L'ordre est celui de Program.cs
// avant ce rangement, et les tâches de fond démarrent dans cet ordre.
public static class ApplicationServicesRegistration
{
    // Ajoute tous les cas d'utilisation de la couche Application, avec les outils communs qu'ils partagent.
    public static IServiceCollection AddWalletFlowUseCases(this IServiceCollection services)
    {
        AddCommonTools(services);
        AddAccountUseCases(services);
        AddMoneyUseCases(services);
        AddAlertAndSupportUseCases(services);

        return services;
    }

    // Tâches de fond : effacent chaque jour chez Keycloak les inscriptions non confirmées dont le lien a expiré (GR Auth), les
    // appareils oubliés depuis un an, les événements du journal de sécurité de plus d'un an (SS §11) et les demandes de support
    // de plus d'un an (GR Admin), envoient les e-mails de la file (SS §9), mettent à jour les soldes jusqu'à 4 fois par jour
    // (GR Comptes), toutes les heures, calculent les suggestions du mois (GR Stratégies), préviennent 7 jours avant la fin d'une
    // autorisation bancaire (GR Comptes) et effacent les vieilles alertes (SS §7), et effacent toutes les heures les attentes
    // expirées et les vieux essais des limites de débit (SS §6). Chaque nuit, elles rapprochent les profils de Keycloak : adresse
    // recopiée (D9), inscriptions abandonnées, profils orphelins. Toutes les 5 minutes, elles préviennent de chaque connexion par
    // code de secours (GR Notifications).
    public static IServiceCollection AddWalletFlowBackgroundTasks(this IServiceCollection services)
    {
        // Le bilan des passages de chaque tâche, que lit le point de santé des tâches (voir HealthConfiguration).
        services.AddSingleton<BackgroundTaskHealth>();

        services.AddHostedService<UnconfirmedAccountsCleanupBackgroundService>();
        services.AddHostedService<KeycloakReconciliationBackgroundService>();
        services.AddHostedService<BackupCodeAlertsBackgroundService>();
        services.AddHostedService<ForgottenDevicesCleanupBackgroundService>();
        services.AddHostedService<SecurityJournalCleanupBackgroundService>();
        services.AddHostedService<SupportRequestsCleanupBackgroundService>();
        services.AddHostedService<EmailRequestsBackgroundService>();
        services.AddHostedService<BankBalancesBackgroundService>();
        services.AddHostedService<SuggestionsBackgroundService>();
        services.AddHostedService<AlertsBackgroundService>();
        services.AddHostedService<AccountDeletionBackgroundService>();
        services.AddHostedService<WaitingStateCleanupBackgroundService>();

        return services;
    }

    // Outils communs : enregistrement avec réessai, journal de sécurité, et effacement des attentes expirées.
    private static void AddCommonTools(IServiceCollection services)
    {
        services.AddScoped<DatabaseChangesSavingService>();
        services.AddScoped<SecurityJournalService>();
        services.AddScoped<ForeignAccessJournalService>();
        services.AddScoped<SecurityJournalCleanupService>();
        services.AddScoped<WaitingStateCleanupService>();
    }

    // Comptes : profils Keycloak, appareils, tâche de nuit, file d'e-mails, double authentification, réglages du compte, export
    // des données et suppression (GR Auth, GR Compte, GR Suppression).
    private static void AddAccountUseCases(IServiceCollection services)
    {
        services.AddScoped<KeycloakEmailCopy>();
        services.AddScoped<KeycloakTokenAccessService>();
        services.AddScoped<KeycloakProfileCreationService>();
        services.AddScoped<InstallationRegistrationService>();
        services.AddScoped<ForgottenDevicesCleanupService>();
        services.AddScoped<KeycloakReconciliationService>();
        services.AddScoped<BackupCodeAlertService>();
        services.AddScoped<KeycloakTwoFactorLinkService>();
        services.AddScoped<KeycloakTwoFactorRemovalService>();
        services.AddScoped<KeycloakPasskeyService>();
        services.AddScoped<UnconfirmedAccountsCleanupService>();
        services.AddScoped<LinkEmailPreparation>();
        services.AddScoped<NoticeEmailPreparation>();
        services.AddScoped<AlertAndSupportEmailPreparation>();
        services.AddScoped<EmailRequestProcessingService>();
        services.AddScoped<ProfileService>();
        services.AddScoped<PersonalNameChangeService>();
        services.AddScoped<DataExportService>();
        services.AddScoped<DeletedAccountBankRevocation>();
        services.AddScoped<AccountDeletionFollowUp>();
        services.AddScoped<AccountDeletionService>();
        services.AddScoped<AccountErasureService>();
    }

    // Argent : catégories, banques, opérations, graphiques et stratégies d'économies (GR Comptes, GR Dépenses, GR Stratégies).
    private static void AddMoneyUseCases(IServiceCollection services)
    {
        services.AddScoped<CategoryListService>();
        services.AddScoped<CategoryCreationService>();
        services.AddScoped<CategoryRenameService>();
        services.AddScoped<CategoryBudgetService>();
        services.AddScoped<CategoryDeletionService>();
        services.AddScoped<BankListService>();
        services.AddScoped<BankAuthorizationStates>();
        services.AddScoped<BankAuthorizationStartService>();
        services.AddScoped<BankFirstTransactionsReading>();
        services.AddScoped<BankConnectionFinishService>();
        services.AddScoped<BankConnectionListService>();
        services.AddScoped<BankBalanceUpdateService>();
        services.AddScoped<BankBackgroundUpdateService>();
        services.AddScoped<BankDisconnectionService>();
        services.AddScoped<BankBalanceTotalService>();
        services.AddScoped<BankTransactionArrival>();
        services.AddScoped<TransactionSearchService>();
        services.AddScoped<TransactionCategoryChangeService>();
        services.AddScoped<TransactionTransferService>();
        services.AddScoped<CategoryExpenseChartService>();
        services.AddScoped<MonthlyTotalsChartService>();
        services.AddScoped<MonthComparisonService>();
        services.AddScoped<SuggestionCalculationService>();
        services.AddScoped<SuggestionListService>();
        services.AddScoped<SuggestionAcceptanceService>();
        services.AddScoped<SuggestionDismissalService>();
    }

    // Alertes, support et administration, avec le lien du support qui désactive la double authentification (GR Notif, GR Admin).
    private static void AddAlertAndSupportUseCases(IServiceCollection services)
    {
        services.AddScoped<AlertPreparation>();
        services.AddScoped<BudgetAlertService>();
        services.AddScoped<BankAuthorizationAlertService>();
        services.AddScoped<AlertCleanupService>();
        services.AddScoped<AlertSettingsService>();
        services.AddScoped<SupportRequestSendingService>();
        services.AddScoped<VisitorSupportRequestService>();
        services.AddScoped<SupportRequestReadingService>();
        services.AddScoped<SupportRequestCleanupService>();
        services.AddScoped<AdministratorAccessService>();
        services.AddScoped<AdministratorOnlyFilter>();
        services.AddScoped<AdminAccountSearchService>();
        services.AddScoped<AdminSignupDeletionService>();
        services.AddScoped<AdminAccountUnlockService>();
        services.AddScoped<AdminTwoFactorLinkService>();
        services.AddScoped<AdminSupportService>();
        services.AddScoped<AdminStatisticsService>();
    }
}
