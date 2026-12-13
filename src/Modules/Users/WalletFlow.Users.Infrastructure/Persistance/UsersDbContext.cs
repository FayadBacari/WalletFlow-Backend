using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Users.Domain;

namespace WalletFlow.Users.Infrastructure.Persistance;

// Tables du schéma users (MPD).
public sealed class UsersDbContext(DbContextOptions<UsersDbContext> options, IUtilisateurCourant utilisateur)
    : ContexteModule(options, utilisateur)
{
    public DbSet<Utilisateur> Utilisateurs => Set<Utilisateur>();

    // Table users.utilisateur, filtrée sur l'utilisateur courant.
    protected override void Configurer(ModelBuilder modele)
    {
        modele.HasDefaultSchema("users");
        var table = modele.Entity<Utilisateur>();
        table.ToTable("utilisateur");
        table.HasKey(u => u.IdUtilisateur);
        table.Property(u => u.IdUtilisateur).ValueGeneratedNever();
        table.Ignore(u => u.SuppressionDemandee);
        table.HasQueryFilter(u => u.SubKeycloak == SubCourant || u.IdUtilisateur == IdCourant);
    }
}
