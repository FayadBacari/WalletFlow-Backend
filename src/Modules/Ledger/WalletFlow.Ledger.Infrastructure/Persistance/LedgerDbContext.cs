using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.Infrastructure.Persistance;

// Tables du schéma ledger (MPD). Les catégories visibles sont celles du système et celles de l'utilisateur.
public sealed class LedgerDbContext(DbContextOptions<LedgerDbContext> options, IUtilisateurCourant utilisateur)
    : ContexteModule(options, utilisateur)
{
    public DbSet<Categorie> Categories => Set<Categorie>();

    public DbSet<Paiement> Paiements => Set<Paiement>();

    public DbSet<RegleClassement> Regles => Set<RegleClassement>();

    public DbSet<ChoixAttente> ChoixAttente => Set<ChoixAttente>();

    // Montants en numeric(19,4), comme le MPD.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
    }

    // Tables categorie, paiement, regle_classement et choix_attente.
    protected override void Configurer(ModelBuilder modele)
    {
        modele.HasDefaultSchema("ledger");

        var categorie = modele.Entity<Categorie>();
        categorie.ToTable("categorie");
        categorie.HasKey(c => c.IdCategorie);
        categorie.Property(c => c.IdCategorie).ValueGeneratedNever();
        categorie.Property(c => c.CodeSysteme);
        categorie.Property(c => c.Nom).HasMaxLength(Categorie.LongueurNomMax);
        categorie.Property(c => c.Couleur).HasMaxLength(7).IsFixedLength();
        categorie.HasOne<Categorie>().WithMany().HasForeignKey(c => c.IdParent).OnDelete(DeleteBehavior.Restrict);
        categorie.HasQueryFilter(c => c.IdUtilisateur == null || c.IdUtilisateur == IdCourant);

        var paiement = modele.Entity<Paiement>();
        paiement.ToTable("paiement");
        paiement.HasKey(p => p.IdPaiement);
        paiement.Property(p => p.IdPaiement).ValueGeneratedNever();
        paiement.Property(p => p.CodeMcc).HasMaxLength(4).IsFixedLength();
        paiement.Property(p => p.Statut).HasConversion(s => s == StatutPaiement.EnAttente ? "en_attente" : "comptabilise", t => t == "en_attente" ? StatutPaiement.EnAttente : StatutPaiement.Comptabilise);
        paiement.Property(p => p.SourceCategorie).HasConversion(s => SourceEnTexte(s), t => SourceDepuis(t));
        paiement.HasOne<Categorie>().WithMany().HasForeignKey(p => p.IdCategorie).OnDelete(DeleteBehavior.Restrict);
        paiement.HasQueryFilter(p => p.IdUtilisateur == IdCourant);

        var regle = modele.Entity<RegleClassement>();
        regle.ToTable("regle_classement");
        regle.HasKey(r => r.IdRegle);
        regle.Property(r => r.IdRegle).ValueGeneratedNever();
        regle.HasOne<Categorie>().WithMany().HasForeignKey(r => r.IdCategorie).OnDelete(DeleteBehavior.Restrict);
        regle.HasQueryFilter(r => r.IdUtilisateur == IdCourant);

        var choix = modele.Entity<ChoixAttente>();
        choix.ToTable("choix_attente");
        choix.HasKey(c => c.IdChoix);
        choix.Property(c => c.IdChoix).ValueGeneratedNever();
        choix.HasOne<Categorie>().WithMany().HasForeignKey(c => c.IdCategorie).OnDelete(DeleteBehavior.Cascade);
        choix.HasQueryFilter(c => c.IdUtilisateur == IdCourant);
    }

    // Origine en texte du MPD.
    private static string SourceEnTexte(SourceCategorie source) => source switch
    {
        SourceCategorie.Manuelle => "manuelle",
        SourceCategorie.Regle => "regle",
        _ => "defaut",
    };

    // Origine depuis le texte du MPD.
    private static SourceCategorie SourceDepuis(string texte) => texte switch
    {
        "manuelle" => SourceCategorie.Manuelle,
        "regle" => SourceCategorie.Regle,
        _ => SourceCategorie.Defaut,
    };
}
