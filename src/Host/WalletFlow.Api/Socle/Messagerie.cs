using JasperFx;
using WalletFlow.Banking.Infrastructure;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Ledger.Infrastructure;
using WalletFlow.Notifications.Infrastructure;
using WalletFlow.Subscriptions.Infrastructure;
using WalletFlow.Users.Infrastructure;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.Postgresql;

namespace WalletFlow.Api.Socle;

// Configuration de Wolverine (ADR 0005) : files locales durables dans PostgreSQL, outbox avec EF Core,
// gestionnaires déclarés explicitement par chaque module, chacun dans sa file quand plusieurs modules
// traitent le même message, tables créées par la migration 002 et jamais par l'application (§5).
// Les messages en échec expirent au bout de 30 jours : ils peuvent porter des données de paiement (§11).
public static class Messagerie
{
    // Durée de conservation d'un message en échec.
    public static readonly TimeSpan DureeLettresMortes = TimeSpan.FromDays(30);

    // Règle Wolverine pour l'application.
    public static void Configurer(WolverineOptions options, IConfiguration configuration)
    {
        options.ServiceName = "WalletFlow";
        options.Discovery.DisableConventionalDiscovery();
        options.PersistMessagesWithPostgresqlUsingDataSourceFromContainer(
            fournisseur => fournisseur.GetRequiredService<SourceDonneesApi>().Source,
            "wolverine");
        options.AutoBuildMessageStorageOnStartup = AutoCreate.None;
        options.UseEntityFrameworkCoreTransactions();
        options.Policies.UseDurableLocalQueues();
        options.MultipleHandlerBehavior = MultipleHandlerBehavior.Separated;

        // Groupe d'un message : son utilisateur. Une file partagée en voies garde ainsi l'ordre de chacun.
        options.MessagePartitioning.ByMessage<IMessageUtilisateur>(m => m.IdUtilisateur.ToString("D"));
        options.Durability.Mode = configuration.GetValue("Messagerie:ModeDurabilite", DurabilityMode.Balanced);
        options.Durability.DeadLetterQueueExpirationEnabled = true;
        options.Durability.DeadLetterQueueExpiration = DureeLettresMortes;

        options.Policies.OnAnyException()
            .RetryWithCooldown(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30))
            .Then.ScheduleRetry(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2))
            .Then.MoveToErrorQueue();

        ModuleUsers.ConfigurerMessagerie(options);
        ModuleBanking.ConfigurerMessagerie(options);
        ModuleLedger.ConfigurerMessagerie(options);
        ModuleSubscriptions.ConfigurerMessagerie(options);
        ModuleNotifications.ConfigurerMessagerie(options);
    }
}
