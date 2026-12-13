using FluentValidation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.Subscriptions.Application.Cas;
using WalletFlow.Subscriptions.Application.Ports;
using WalletFlow.Subscriptions.Contracts;
using WalletFlow.Subscriptions.Infrastructure.Http;
using WalletFlow.Subscriptions.Infrastructure.Messagerie;
using WalletFlow.Subscriptions.Infrastructure.Persistance;
using Wolverine;

namespace WalletFlow.Subscriptions.Infrastructure;

// Assemblage du module Subscriptions : services, messages et routes.
public static class ModuleSubscriptions
{
    // Enregistre les services du module.
    public static IServiceCollection AjouterModuleSubscriptions(this IServiceCollection services)
    {
        services.AjouterContexteModule<SubscriptionsDbContext>();
        services.AddScoped<UniteDeTravailSubscriptions>();
        services.AddScoped<IUniteDeTravailSubscriptions>(f => f.GetRequiredService<UniteDeTravailSubscriptions>());
        services.AddScoped<IDepotSubscriptions, DepotSubscriptions>();
        services.AddScoped<IAbonnements, Abonnements>();
        services.AddSingleton<IRegistreSubscriptions, RegistreSubscriptions>();

        services.AddScoped<GestionAbonnements>();
        services.AddScoped<SuivreAbonnements>();
        services.AddScoped<OublierPaiements>();
        services.AddScoped<ActualiserActivite>();
        services.AddScoped<ISuppressionDonneesUtilisateur, SuppressionSubscriptions>();
        services.AddScoped<IExportDonneesUtilisateur, ExportAbonnements>();
        services.AddSingleton<ITachePlanifiee, TacheActiviteQuotidienne>();
        services.AddValidatorsFromAssemblyContaining<ValidationAbonnement>(ServiceLifetime.Singleton);
        return services;
    }

    // Déclare les gestionnaires de messages du module.
    public static void ConfigurerMessagerie(WolverineOptions options)
    {
        options.Discovery.IncludeType(typeof(GestionnaireDebits));
        options.Discovery.IncludeType(typeof(GestionnaireActivite));
    }

    // Déclare les routes du module.
    public static IEndpointRouteBuilder MapperModuleSubscriptions(this IEndpointRouteBuilder routes)
    {
        PointsEntreeSubscriptions.Mapper(routes);
        return routes;
    }
}
