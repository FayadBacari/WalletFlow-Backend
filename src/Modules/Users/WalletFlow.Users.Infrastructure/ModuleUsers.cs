using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.Users.Application.Cas;
using WalletFlow.Users.Application.Ports;
using WalletFlow.Users.Contracts;
using WalletFlow.Users.Infrastructure.Http;
using WalletFlow.Users.Infrastructure.Keycloak;
using WalletFlow.Users.Infrastructure.Messagerie;
using WalletFlow.Users.Infrastructure.Persistance;
using Wolverine;

namespace WalletFlow.Users.Infrastructure;

// Assemblage du module Users : services, messages et routes.
public static class ModuleUsers
{
    // Enregistre les services du module.
    public static IServiceCollection AjouterModuleUsers(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OptionsCgu>()
            .Bind(configuration.GetSection("Cgu"))
            .Validate(o => o.VersionCourante is { Length: >= 1 and <= 20 }, "Cgu:VersionCourante est obligatoire (20 caractères au plus).")
            .ValidateOnStart();
        services.AddOptions<OptionsKeycloak>()
            .Bind(configuration.GetSection(OptionsKeycloak.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OptionsKeycloak>, ValidationOptionsKeycloak>();

        services.AjouterContexteModule<UsersDbContext>();
        services.AddScoped<UniteDeTravailUsers>();
        services.AddScoped<IUniteDeTravailUsers>(f => f.GetRequiredService<UniteDeTravailUsers>());
        services.AddScoped<DepotUtilisateurs>();
        services.AddScoped<IDepotUtilisateurs>(f => f.GetRequiredService<DepotUtilisateurs>());
        services.AddScoped<ILecteurContacts, LecteurContacts>();
        services.AddScoped<IExportDonneesUtilisateur, ExportProfil>();
        services.AddSingleton<RegistreUtilisateurs>();
        services.AddSingleton<IRegistreUtilisateurs>(f => f.GetRequiredService<RegistreUtilisateurs>());
        services.AddHttpClient<IAdministrationIdentites, AdministrationKeycloak>();

        services.AddScoped<OuvrirSession>();
        services.AddScoped<GestionProfil>();
        services.AddScoped<SupprimerCompte>();
        services.AddScoped<TraiterInactivite>();
        services.AddScoped<ExporterDonnees>();
        services.AddSingleton<ITachePlanifiee, TacheInactivite>();
        services.AddValidatorsFromAssemblyContaining<ValidationAccepterCgu>(ServiceLifetime.Singleton);
        return services;
    }

    // Déclare les gestionnaires de messages du module.
    public static void ConfigurerMessagerie(WolverineOptions options) =>
        options.Discovery.IncludeType(typeof(GestionnaireSuppressionCompte));

    // Déclare les routes du module.
    public static IEndpointRouteBuilder MapperModuleUsers(this IEndpointRouteBuilder routes)
    {
        PointsEntreeUsers.Mapper(routes);
        return routes;
    }

    // Middleware de session, placé après l'authentification.
    public static IApplicationBuilder UtiliserSessionUtilisateur(this IApplicationBuilder application) =>
        application.UseMiddleware<MiddlewareSession>();
}
