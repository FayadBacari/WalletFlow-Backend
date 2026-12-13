using FluentValidation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Ledger.Application.Cas;
using WalletFlow.Ledger.Application.Ports;
using WalletFlow.Ledger.Contracts;
using WalletFlow.Ledger.Infrastructure.Http;
using WalletFlow.Ledger.Infrastructure.Messagerie;
using WalletFlow.Ledger.Infrastructure.Persistance;
using Wolverine;
using Wolverine.Configuration;

namespace WalletFlow.Ledger.Infrastructure;

// Assemblage du module Ledger : services, messages et routes.
public static class ModuleLedger
{
    // File locale des paiements reçus et des connexions supprimées : un message à la fois, dans l'ordre
    // d'arrivée, car le paquet qui porte les attentes doit passer après les paiements comptabilisés (RG-SYN-06).
    public const string FilePaiements = "ledger-paiements";

    // Enregistre les services du module.
    public static IServiceCollection AjouterModuleLedger(this IServiceCollection services)
    {
        services.AjouterContexteModule<LedgerDbContext>();
        services.AddScoped<UniteDeTravailLedger>();
        services.AddScoped<IUniteDeTravailLedger>(f => f.GetRequiredService<UniteDeTravailLedger>());
        services.AddScoped<IDepotLedger, DepotLedger>();
        services.AddScoped<RequetesLedger>();
        services.AddScoped<IRequetesLedger>(f => f.GetRequiredService<RequetesLedger>());
        services.AddScoped<IHistoriqueDebits>(f => f.GetRequiredService<RequetesLedger>());

        services.AddScoped<GestionCategories>();
        services.AddScoped<GestionPaiements>();
        services.AddScoped<GestionRegles>();
        services.AddScoped<Statistiques>();
        services.AddScoped<EnregistrerPaiements>();
        services.AddScoped<SupprimerPaiementsConnexion>();
        services.AddScoped<ISuppressionDonneesUtilisateur, SuppressionLedger>();
        services.AddScoped<IExportDonneesUtilisateur, ExportPaiements>();
        services.AddScoped<IExportDonneesUtilisateur, ExportCategories>();
        services.AddScoped<IExportDonneesUtilisateur, ExportRegles>();
        services.AddScoped<IExportDonneesUtilisateur, ExportChoixAttente>();
        services.AddValidatorsFromAssemblyContaining<ValidationCategorie>(ServiceLifetime.Singleton);
        return services;
    }

    // Déclare les gestionnaires de messages du module et la file des paiements, partagée en 5 voies par
    // utilisateur : les paquets d'un utilisateur passent dans l'ordre, un à la fois, sans faire attendre les
    // utilisateurs des autres voies (le groupe d'un message est fixé par Messagerie).
    public static void ConfigurerMessagerie(WolverineOptions options)
    {
        options.Discovery.IncludeType(typeof(GestionnairePaiements));
        options.LocalQueue(FilePaiements).PartitionProcessingByGroupId(PartitionSlots.Five).AddStickyHandler(typeof(GestionnairePaiements));
    }

    // Déclare les routes du module.
    public static IEndpointRouteBuilder MapperModuleLedger(this IEndpointRouteBuilder routes)
    {
        PointsEntreeLedger.Mapper(routes);
        return routes;
    }
}
