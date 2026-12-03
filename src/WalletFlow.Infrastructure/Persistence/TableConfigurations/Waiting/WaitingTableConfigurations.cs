using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence.Rows;

namespace WalletFlow.Infrastructure.Persistence.TableConfigurations.Waiting;

// Relie PendingBankAuthorizationRow à la table autorisation_attente du script SQL.
public class PendingBankAuthorizationTableConfiguration : IEntityTypeConfiguration<PendingBankAuthorizationRow>
{
    // Appelée par EF Core au démarrage (nom imposé par le framework).
    public void Configure(EntityTypeBuilder<PendingBankAuthorizationRow> builder)
    {
        builder.ToTable("autorisation_attente");
        builder.HasKey(nameof(PendingBankAuthorizationRow.StateHash));
        builder.Property(nameof(PendingBankAuthorizationRow.StateHash)).HasColumnName("empreinte_state").HasColumnType("char(64)");
        builder.Property(nameof(PendingBankAuthorizationRow.BankName)).HasColumnName("nom_banque_attente");
        builder.Property(nameof(PendingBankAuthorizationRow.StartedAt)).HasColumnName("date_debut_attente");
        builder.Property(nameof(PendingBankAuthorizationRow.ExpiresAt)).HasColumnName("date_expiration_state");
        builder.Property(nameof(PendingBankAuthorizationRow.RenewedConnectionId)).HasColumnName("id_connexion_renouvelee");
        builder.Property(nameof(PendingBankAuthorizationRow.UserId)).HasColumnName("id_utilisateur");

        // Une autorisation en attente disparaît avec son compte, et avec la connexion qu'elle renouvelle (ON DELETE CASCADE). En
        // base, la clé de la connexion porte aussi l'utilisateur : une autorisation ne renouvelle jamais la connexion d'un autre.
        builder.HasOne<User>().WithMany().HasForeignKey(nameof(PendingBankAuthorizationRow.UserId)).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<BankConnection>().WithMany().HasForeignKey(nameof(PendingBankAuthorizationRow.RenewedConnectionId)).OnDelete(DeleteBehavior.Cascade);
    }
}

// Relie CountedAttemptRow à la table essai_limite du script SQL.
public class CountedAttemptTableConfiguration : IEntityTypeConfiguration<CountedAttemptRow>
{
    // Appelée par EF Core au démarrage (nom imposé par le framework).
    public void Configure(EntityTypeBuilder<CountedAttemptRow> builder)
    {
        builder.ToTable("essai_limite");
        builder.HasKey(nameof(CountedAttemptRow.Id));
        builder.Property(nameof(CountedAttemptRow.Id)).HasColumnName("id_essai").ValueGeneratedOnAdd();
        builder.Property(nameof(CountedAttemptRow.KeyHash)).HasColumnName("cle_limite").HasColumnType("char(64)");
        builder.Property(nameof(CountedAttemptRow.CountedAt)).HasColumnName("date_essai");
    }
}

// Relie UserLockRow à la table verrou_utilisateur du script SQL. La version de la ligne (xmin) fait échouer l'enregistrement si
// une autre écriture du même domaine est passée depuis la lecture du verrou.
public class UserLockTableConfiguration : IEntityTypeConfiguration<UserLockRow>
{
    // Appelée par EF Core au démarrage (nom imposé par le framework).
    public void Configure(EntityTypeBuilder<UserLockRow> builder)
    {
        builder.ToTable("verrou_utilisateur");
        builder.HasKey(nameof(UserLockRow.UserId), nameof(UserLockRow.Domain));
        builder.Property(nameof(UserLockRow.UserId)).HasColumnName("id_utilisateur");
        builder.Property(nameof(UserLockRow.Domain)).HasColumnName("domaine_verrou");
        builder.Property(nameof(UserLockRow.Version)).HasColumnName("version_verrou");
        RowVersionConfiguration.AddRowVersion(builder);

        // Un verrou disparaît avec son compte (ON DELETE CASCADE).
        builder.HasOne<User>().WithMany().HasForeignKey(nameof(UserLockRow.UserId)).OnDelete(DeleteBehavior.Cascade);
    }
}
