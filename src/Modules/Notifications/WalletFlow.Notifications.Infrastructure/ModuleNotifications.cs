using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.Notifications.Application.Cas;
using WalletFlow.Notifications.Application.Ports;
using WalletFlow.Notifications.Infrastructure.Emails;
using WalletFlow.Notifications.Infrastructure.Http;
using WalletFlow.Notifications.Infrastructure.Messagerie;
using WalletFlow.Notifications.Infrastructure.Persistance;
using Wolverine;

namespace WalletFlow.Notifications.Infrastructure;

// Assemblage du module Notifications : services, messages et routes.
public static class ModuleNotifications
{
    // Enregistre les services du module.
    public static IServiceCollection AjouterModuleNotifications(this IServiceCollection services, IConfiguration configuration)
    {
        services.AjouterContexteModule<NotificationsDbContext>();
        services.AddScoped<UniteDeTravailNotifications>();
        services.AddScoped<IUniteDeTravailNotifications>(f => f.GetRequiredService<UniteDeTravailNotifications>());
        services.AddScoped<IDepotNotifications, DepotNotifications>();
        services.AddScoped<IRequetesNotifications, RequetesNotifications>();
        services.AddSingleton<IPurgeAlertes, PurgeAlertes>();

        services.AddOptions<OptionsEmails>().Bind(configuration.GetSection("Emails")).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<IValidateOptions<OptionsEmails>, ValidationOptionsEmails>();
        services.AddSingleton<JournalEmails>();
        services.AddSingleton<IEnvoiEmails>(f => f.GetRequiredService<IOptions<OptionsEmails>>().Value.Mode == ModeEnvoi.Smtp
            ? ActivatorUtilities.CreateInstance<EnvoiSmtp>(f)
            : ActivatorUtilities.CreateInstance<EnvoiDossier>(f));

        services.AddScoped<EnregistrerAlertes>();
        services.AddScoped<OublierAlertes>();
        services.AddScoped<GestionAlertes>();
        services.AddScoped<EnvoyerEmailAlerte>();
        services.AddScoped<EnvoyerEmailInactivite>();
        services.AddScoped<PurgerAlertes>();
        services.AddScoped<ISuppressionDonneesUtilisateur, SuppressionNotifications>();
        services.AddScoped<IExportDonneesUtilisateur, ExportAlertes>();
        services.AddSingleton<ITachePlanifiee, TachePurgeAlertes>();
        return services;
    }

    // Déclare les gestionnaires de messages du module.
    public static void ConfigurerMessagerie(WolverineOptions options)
    {
        options.Discovery.IncludeType(typeof(GestionnaireAlertes));
        options.Discovery.IncludeType(typeof(GestionnaireEmails));
        options.Discovery.IncludeType(typeof(GestionnairePurge));
    }

    // Déclare les routes du module.
    public static IEndpointRouteBuilder MapperModuleNotifications(this IEndpointRouteBuilder routes)
    {
        PointsEntreeNotifications.Mapper(routes);
        return routes;
    }
}
