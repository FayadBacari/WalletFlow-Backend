using Microsoft.EntityFrameworkCore;
using WalletFlow.Banking.Domain;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;

namespace WalletFlow.Banking.Infrastructure.Persistance;

// Tables du schéma banking (MPD et migration 003), filtrées sur l'utilisateur courant. Les clés étrangères
// du MPD sont déclarées pour qu'EF écrive les lignes dans l'ordre (client, connexion, comptes).
public sealed class BankingDbContext(DbContextOptions<BankingDbContext> options, IUtilisateurCourant utilisateur)
    : ContexteModule(options, utilisateur)
{
    public DbSet<ClientBancaire> Clients => Set<ClientBancaire>();

    public DbSet<Connexion> Connexions => Set<Connexion>();

    public DbSet<Compte> Comptes => Set<Compte>();

    // Tables client_bancaire, connexion et compte.
    protected override void Configurer(ModelBuilder modele)
    {
        modele.HasDefaultSchema("banking");

        var client = modele.Entity<ClientBancaire>();
        client.ToTable("client_bancaire");
        client.HasKey(c => c.IdUtilisateur);
        client.Property(c => c.IdUtilisateur).ValueGeneratedNever();
        client.HasQueryFilter(c => c.IdUtilisateur == IdCourant);

        var connexion = modele.Entity<Connexion>();
        connexion.ToTable("connexion");
        connexion.HasKey(c => c.IdConnexion);
        connexion.Property(c => c.IdConnexion).ValueGeneratedNever();
        connexion.Property(c => c.Etat).HasConversion(e => EtatEnTexte(e), t => EtatDepuis(t));
        connexion.HasQueryFilter(c => c.IdUtilisateur == IdCourant);
        connexion.HasAlternateKey(c => new { c.IdConnexion, c.IdUtilisateur });
        connexion.HasOne<ClientBancaire>().WithMany().HasForeignKey(c => c.IdUtilisateur).OnDelete(DeleteBehavior.Restrict);

        var compte = modele.Entity<Compte>();
        compte.ToTable("compte");
        compte.HasKey(c => c.IdCompte);
        compte.Property(c => c.IdCompte).ValueGeneratedNever();
        compte.Property(c => c.Type).HasConversion(t => TypeEnTexte(t), t => TypeDepuis(t));
        compte.HasQueryFilter(c => c.IdUtilisateur == IdCourant);
        compte.HasOne<Connexion>()
            .WithMany()
            .HasForeignKey(c => new { c.IdConnexion, c.IdUtilisateur })
            .HasPrincipalKey(c => new { c.IdConnexion, c.IdUtilisateur })
            .OnDelete(DeleteBehavior.ClientNoAction); // la base supprime les comptes (cascade) ; l'API n'a pas le droit DELETE sur compte
    }

    // État en texte du MPD.
    private static string EtatEnTexte(EtatConnexion etat) => etat switch
    {
        EtatConnexion.Active => "active",
        EtatConnexion.ConsentementExpire => "consentement_expire",
        _ => "en_erreur",
    };

    // État depuis le texte du MPD.
    private static EtatConnexion EtatDepuis(string texte) => texte switch
    {
        "active" => EtatConnexion.Active,
        "consentement_expire" => EtatConnexion.ConsentementExpire,
        _ => EtatConnexion.EnErreur,
    };

    // Type en texte du MPD.
    private static string TypeEnTexte(TypeCompte type) => type switch
    {
        TypeCompte.Courant => "courant",
        TypeCompte.Epargne => "epargne",
        TypeCompte.Carte => "carte",
        TypeCompte.Credit => "credit",
        _ => "autre",
    };

    // Type depuis le texte du MPD.
    private static TypeCompte TypeDepuis(string texte) => texte switch
    {
        "courant" => TypeCompte.Courant,
        "epargne" => TypeCompte.Epargne,
        "carte" => TypeCompte.Carte,
        "credit" => TypeCompte.Credit,
        _ => TypeCompte.Autre,
    };
}
