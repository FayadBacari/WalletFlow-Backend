using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WalletFlow.Domain.Suggestions;

namespace WalletFlow.Infrastructure.Persistence.TableConfigurations.Suggestions;

// Relie l'entité RealizedSaving à la table economie_realisee du script SQL.
public class RealizedSavingTableConfiguration : IEntityTypeConfiguration<RealizedSaving>
{
    // Appelée par EF Core au démarrage (nom imposé par le framework).
    public void Configure(EntityTypeBuilder<RealizedSaving> builder)
    {
        builder.ToTable("economie_realisee");

        // Une seule économie par stratégie et par mois : la clé est faite des deux.
        builder.HasKey(nameof(RealizedSaving.SuggestionId), nameof(RealizedSaving.Month));
        builder.Property(nameof(RealizedSaving.SuggestionId)).HasColumnName("id_suggestion").ValueGeneratedNever();
        builder.Property(nameof(RealizedSaving.Month)).HasColumnName("mois_economie").ValueGeneratedNever();

        builder.Property(nameof(RealizedSaving.AmountInCents)).HasColumnName("montant_economie");

        // Une économie suit sa stratégie : elle disparaît avec elle (ON DELETE CASCADE).
        builder.HasOne<SavingsSuggestion>().WithMany()
            .HasForeignKey(nameof(RealizedSaving.SuggestionId))
            .OnDelete(DeleteBehavior.Cascade);
    }
}
