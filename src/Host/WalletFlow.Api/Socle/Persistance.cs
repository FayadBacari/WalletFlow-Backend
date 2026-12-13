using Npgsql;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using WalletFlow.BuildingBlocks.Infrastructure.Messagerie;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.BuildingBlocks.Infrastructure.Planification;
using WalletFlow.BuildingBlocks.Infrastructure.Utilisateurs;

namespace WalletFlow.Api.Socle;

// Services communs à tous les modules : bases, utilisateur courant, horloge, journal, planification.
public static class Persistance
{
    // Enregistre les sources de données (rôles walletflow_api et walletflow_systeme) et les services communs.
    // L'application refuse de démarrer si une chaîne de connexion manque (§8).
    public static IServiceCollection AjouterSocle(this IServiceCollection services, IConfiguration configuration)
    {
        var api = configuration.GetConnectionString("WalletFlowApi");
        var systeme = configuration.GetConnectionString("WalletFlowSysteme");
        if (string.IsNullOrWhiteSpace(api) || string.IsNullOrWhiteSpace(systeme))
        {
            throw new InvalidOperationException(
                "Les chaînes de connexion WalletFlowApi et WalletFlowSysteme sont obligatoires.");
        }

        var maxApi = configuration.GetValue("Persistance:ConnexionsMaxApi", 40);
        var maxSysteme = configuration.GetValue("Persistance:ConnexionsMaxSysteme", 10);
        services.AddSingleton(_ => new SourceDonneesApi(CreerSource(api, "walletflow-api", maxApi)));
        services.AddSingleton(_ => new SourceDonneesSysteme(CreerSource(systeme, "walletflow-systeme", maxSysteme)));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<GardeTransaction>();
        services.AddSingleton<JournalSecurite>();
        services.AddSingleton<ExecuteurUtilisateur>();
        services.AddScoped<UtilisateurCourant>();
        services.AddScoped<IUtilisateurCourant>(f => f.GetRequiredService<UtilisateurCourant>());
        services.AddScoped<IPublicateurMessages, PublicateurMessages>();
        services.AddScoped<ISuppressionDonneesUtilisateur, SuppressionLettresMortes>();

        services.AddOptions<OptionsPlanification>().Bind(configuration.GetSection("Planification"));
        services.AddSingleton<PublicationPlanifiee>();
        services.AddSingleton<PlanificateurTaches>();
        services.AddHostedService(f => f.GetRequiredService<PlanificateurTaches>());

        services.AddHealthChecks().AddCheck<ControleBase>("base");
        return services;
    }

    // Source de données nommée (visible dans pg_stat_activity), au pool borné : une fois plein, les requêtes
    // attendent une connexion libre au lieu d'en ouvrir au-delà de ce que le serveur accepte (max_connections
    // doit couvrir la somme des pools de toutes les instances).
    private static NpgsqlDataSource CreerSource(string chaine, string nomApplication, int connexionsMax)
    {
        var constructeur = new NpgsqlDataSourceBuilder(chaine);
        constructeur.ConnectionStringBuilder.ApplicationName ??= nomApplication;
        constructeur.ConnectionStringBuilder.MaxPoolSize = connexionsMax;
        return constructeur.Build();
    }
}
