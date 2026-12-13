using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Subscriptions.Domain;

namespace WalletFlow.Subscriptions.Infrastructure.Persistance;

// Tables du schéma subscriptions (MPD).
public sealed class SubscriptionsDbContext(DbContextOptions<SubscriptionsDbContext> options, IUtilisateurCourant utilisateur)
    : ContexteModule(options, utilisateur)
{
    public DbSet<Abonnement> Abonnements => Set<Abonnement>();

    public DbSet<Prelevement> Prelevements => Set<Prelevement>();

    // Montants en numeric(19,4), comme le MPD.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
    }

    // Tables abonnement et prelevement.
    protected override void Configurer(ModelBuilder modele)
    {
        modele.HasDefaultSchema("subscriptions");

        var abonnement = modele.Entity<Abonnement>();
        abonnement.ToTable("abonnement");
        abonnement.HasKey(a => a.IdAbonnement);
        abonnement.Property(a => a.IdAbonnement).ValueGeneratedNever();
        abonnement.HasAlternateKey(a => new { a.IdAbonnement, a.IdUtilisateur });
        abonnement.Property(a => a.Periodicite).HasConversion(p => PeriodiciteEnTexte(p), t => PeriodiciteDepuis(t));
        abonnement.Property(a => a.Decision).HasConversion(d => DecisionEnTexte(d), t => DecisionDepuis(t));
        abonnement.Property(a => a.Activite).HasConversion(a => a == Activite.Actif ? "actif" : "termine", t => t == "actif" ? Activite.Actif : Activite.Termine);
        abonnement.HasQueryFilter(a => a.IdUtilisateur == IdCourant);

        var prelevement = modele.Entity<Prelevement>();
        prelevement.ToTable("prelevement");
        prelevement.HasKey(p => p.IdPaiement);
        prelevement.Property(p => p.IdPaiement).ValueGeneratedNever();
        prelevement.HasOne<Abonnement>().WithMany()
            .HasForeignKey(p => new { p.IdAbonnement, p.IdUtilisateur })
            .HasPrincipalKey(a => new { a.IdAbonnement, a.IdUtilisateur })
            .OnDelete(DeleteBehavior.Cascade);
        prelevement.HasQueryFilter(p => p.IdUtilisateur == IdCourant);
    }

    // Périodicité en texte du MPD.
    private static string PeriodiciteEnTexte(Periodicite periodicite) => periodicite switch
    {
        Periodicite.Hebdomadaire => "hebdomadaire",
        Periodicite.Mensuelle => "mensuelle",
        Periodicite.Trimestrielle => "trimestrielle",
        _ => "annuelle",
    };

    // Périodicité depuis le texte du MPD.
    private static Periodicite PeriodiciteDepuis(string texte) => texte switch
    {
        "hebdomadaire" => Periodicite.Hebdomadaire,
        "mensuelle" => Periodicite.Mensuelle,
        "trimestrielle" => Periodicite.Trimestrielle,
        _ => Periodicite.Annuelle,
    };

    // Décision en texte du MPD.
    private static string DecisionEnTexte(Decision decision) => decision switch
    {
        Decision.Confirme => "confirme",
        Decision.Ignore => "ignore",
        _ => "a_confirmer",
    };

    // Décision depuis le texte du MPD.
    private static Decision DecisionDepuis(string texte) => texte switch
    {
        "confirme" => Decision.Confirme,
        "ignore" => Decision.Ignore,
        _ => Decision.AConfirmer,
    };
}
