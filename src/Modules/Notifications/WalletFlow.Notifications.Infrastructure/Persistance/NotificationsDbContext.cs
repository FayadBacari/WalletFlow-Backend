using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Notifications.Domain;

namespace WalletFlow.Notifications.Infrastructure.Persistance;

// Table du schéma notifications (MPD).
public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options, IUtilisateurCourant utilisateur)
    : ContexteModule(options, utilisateur)
{
    public DbSet<Alerte> Alertes => Set<Alerte>();

    // Montants en numeric(19,4), comme le MPD.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
    }

    // Table alerte.
    protected override void Configurer(ModelBuilder modele)
    {
        modele.HasDefaultSchema("notifications");

        var alerte = modele.Entity<Alerte>();
        alerte.ToTable("alerte");
        alerte.HasKey(a => a.IdAlerte);
        alerte.Property(a => a.IdAlerte).ValueGeneratedNever();
        alerte.Property(a => a.Type).HasConversion(t => TypeEnTexte(t), t => TypeDepuis(t));
        alerte.HasQueryFilter(a => a.IdUtilisateur == IdCourant);
    }

    // Type en texte du MPD.
    public static string TypeEnTexte(TypeAlerte type) => type switch
    {
        TypeAlerte.Doublon => "doublon",
        TypeAlerte.HaussePrix => "hausse_prix",
        TypeAlerte.ConsentementBientotExpire => "consentement_bientot_expire",
        TypeAlerte.ConsentementExpire => "consentement_expire",
        _ => "connexion_en_erreur",
    };

    // Type depuis le texte du MPD.
    private static TypeAlerte TypeDepuis(string texte) => texte switch
    {
        "doublon" => TypeAlerte.Doublon,
        "hausse_prix" => TypeAlerte.HaussePrix,
        "consentement_bientot_expire" => TypeAlerte.ConsentementBientotExpire,
        "consentement_expire" => TypeAlerte.ConsentementExpire,
        _ => TypeAlerte.ConnexionEnErreur,
    };
}
