using FluentValidation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WalletFlow.Banking.Application.Cas;
using WalletFlow.Banking.Application.Ports;
using WalletFlow.Banking.Contracts;
using WalletFlow.Banking.Infrastructure.Http;
using WalletFlow.Banking.Infrastructure.Messagerie;
using WalletFlow.Banking.Infrastructure.Persistance;
using WalletFlow.Banking.Infrastructure.SaltEdge;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using Wolverine;

namespace WalletFlow.Banking.Infrastructure;

// Assemblage du module Banking : services, client Salt Edge, messages et routes.
public static class ModuleBanking
{
    // Enregistre les services du module.
    public static IServiceCollection AjouterModuleBanking(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OptionsBanking>()
            .Bind(configuration.GetSection(OptionsBanking.Section))
            .Validate(o => o.MoisHistorique is >= 1 and <= 24, "Banking:MoisHistorique va de 1 à 24 (RG-SYN-01).")
            .ValidateOnStart();
        services.AddOptions<OptionsSaltEdge>()
            .Bind(configuration.GetSection(OptionsSaltEdge.Section))
            .ValidateDataAnnotations()
            .Validate(o => o.AdresseApi.EndsWith('/'), "SaltEdge:AdresseApi se termine par une barre oblique.")
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<OptionsSaltEdge>, ValidationOptionsSaltEdge>();

        services.AjouterContexteModule<BankingDbContext>();
        services.AddScoped<UniteDeTravailBanking>();
        services.AddScoped<IUniteDeTravailBanking>(f => f.GetRequiredService<UniteDeTravailBanking>());
        services.AddScoped<IDepotBanking, DepotBanking>();
        services.AddSingleton<IRegistreBanking, RegistreBanking>();
        services.AddScoped<IComptesBancaires, ComptesBancaires>();
        services.AddScoped<IConnexionsBancaires, ConnexionsBancaires>();
        services.AddTransient<SignatureSaltEdge>();
        // Pipeline propre à Salt Edge (ses délais remplacent ceux par défaut) ; la signature, plus interne, est
        // recalculée à chaque tentative.
#pragma warning disable EXTEXP0001 // Seul moyen offert de remplacer le pipeline par défaut d'un client ; un test d'intégration en vérifie l'effet.
        var saltEdge = services.AddHttpClient<IFournisseurBancaire, ClientSaltEdge>(c => c.Timeout = ClientSaltEdge.DelaiClient)
            .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        saltEdge.AddStandardResilienceHandler(ClientSaltEdge.Resilience);
        saltEdge.AddHttpMessageHandler<SignatureSaltEdge>();

        services.AddScoped<GestionConnexions>();
        services.AddScoped<SynchroniserConnexion>();
        services.AddScoped<VerifierConnexion>();
        services.AddScoped<ISuppressionDonneesUtilisateur, SuppressionBanking>();
        services.AddScoped<IExportDonneesUtilisateur, ExportBanking>();
        services.AddSingleton<ITachePlanifiee, TacheVerificationQuotidienne>();
        services.AddValidatorsFromAssemblyContaining<ValidationOuvrirConnexion>(ServiceLifetime.Singleton);
        return services;
    }

    // Déclare les gestionnaires de messages du module.
    public static void ConfigurerMessagerie(WolverineOptions options)
    {
        options.Discovery.IncludeType(typeof(GestionnaireCallbacks));
        options.Discovery.IncludeType(typeof(GestionnaireVerification));
    }

    // Déclare les routes du module.
    public static IEndpointRouteBuilder MapperModuleBanking(this IEndpointRouteBuilder routes)
    {
        PointsEntreeBanking.Mapper(routes);
        return routes;
    }
}
