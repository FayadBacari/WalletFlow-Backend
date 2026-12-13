using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.BuildingBlocks.Infrastructure.Persistance;

// Base des contextes EF des modules : conventions du MPD et utilisateur courant pour les filtres globaux,
// première des quatre protections d'isolation (§4). Le schéma reste tenu par les scripts SQL (ADR 0006).
public abstract class ContexteModule(DbContextOptions options, IUtilisateurCourant utilisateur) : DbContext(options)
{
    // Utilisateur courant pour les filtres globaux ; valeur vide s'il n'est pas connu (aucune ligne).
    protected IdUtilisateur IdCourant => utilisateur.EstConnu ? utilisateur.Id : default;

    // Identifiant Keycloak courant pour les filtres globaux ; vide s'il n'est pas connu.
    protected string SubCourant => utilisateur.SubKeycloak ?? string.Empty;

    // Conversions des objets valeur partagés.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.AppliquerConversions();

    // Modèle du module, puis noms de colonnes du MPD.
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        Configurer(modelBuilder);
        modelBuilder.AppliquerNomsDeColonnes();
    }

    // Tables, clés et filtres du module.
    protected abstract void Configurer(ModelBuilder modele);
}

// Enregistrement des contextes EF des modules.
public static class EnregistrementContextes
{
    // Contexte branché sur le rôle walletflow_api, avec la garde « pas de requête hors transaction ».
    public static IServiceCollection AjouterContexteModule<TContexte>(this IServiceCollection services)
        where TContexte : DbContext =>
        services.AddDbContext<TContexte>((fournisseur, options) => options
            .UseNpgsql(fournisseur.GetRequiredService<SourceDonneesApi>().Source)
            .AddInterceptors(fournisseur.GetRequiredService<GardeTransaction>()));
}
