using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence.DatabaseCodes;

namespace WalletFlow.Infrastructure.Persistence.TableConfigurations.AccountsAndCategories;

// Relie l'entité BankConnection à la table connexion_bancaire du script SQL.
public class BankConnectionTableConfiguration : IEntityTypeConfiguration<BankConnection>
{
    // Le nom, dans le modèle d'EF Core, de la date de la dernière mise à jour en arrière-plan : un détail de la base, pas du Domain.
    public const string BackgroundUpdatedAtProperty = "BackgroundUpdatedAt";

    // Appelée par EF Core au démarrage (nom imposé par le framework).
    public void Configure(EntityTypeBuilder<BankConnection> builder)
    {
        builder.ToTable("connexion_bancaire");

        // L'identifiant est créé par l'entité elle-même, jamais par EF Core.
        builder.HasKey(nameof(BankConnection.Id));
        builder.Property(nameof(BankConnection.Id)).HasColumnName("id_connexion").ValueGeneratedNever();

        builder.Property(nameof(BankConnection.ExternalConnectionId)).HasColumnName("id_connexion_externe");
        builder.Property(nameof(BankConnection.BankName)).HasColumnName("nom_banque");
        builder.Property(nameof(BankConnection.Status)).HasColumnName("statut_connexion")
            .HasConversion(BankConnectionStatusDatabaseCodes.Table.Converter);
        builder.Property(nameof(BankConnection.AuthorizationExpiresAt)).HasColumnName("date_expiration_autorisation");
        builder.Property(nameof(BankConnection.UserId)).HasColumnName("id_utilisateur");

        // date_mise_a_jour_fond : seule la tâche de fond l'écrit, par une écriture immédiate qui note le départ d'une mise à jour
        // (voir BankConnectionRepository.TryStartBackgroundUpdateAsync). EF Core ne l'écrit jamais, ni à l'ajout, ni ensuite.
        var backgroundUpdatedAt = builder.Property<DateTime?>(BackgroundUpdatedAtProperty).HasColumnName("date_mise_a_jour_fond").Metadata;
        backgroundUpdatedAt.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        backgroundUpdatedAt.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        // Une connexion bancaire appartient à un utilisateur et disparaît avec lui (ON DELETE CASCADE).
        builder.HasOne<User>().WithMany()
            .HasForeignKey(nameof(BankConnection.UserId))
            .OnDelete(DeleteBehavior.Cascade);

        // Une mise à jour, un renouvellement ou une suppression simultanés font échouer l'enregistrement (voir IDatabaseUnitOfWork).
        RowVersionConfiguration.AddRowVersion(builder);
    }
}
