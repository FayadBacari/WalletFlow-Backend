using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Infrastructure.Persistence.DatabaseCodes;

namespace WalletFlow.Infrastructure.Persistence.TableConfigurations.UsersAndSecurity;

// Relie l'entité User à la table utilisateur du script SQL.
public class UserTableConfiguration : IEntityTypeConfiguration<User>
{
    // Appelée par EF Core au démarrage (nom imposé par le framework).
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("utilisateur");

        // L'identifiant est créé par l'entité elle-même, jamais par EF Core.
        builder.HasKey(nameof(User.Id));
        builder.Property(nameof(User.Id)).HasColumnName("id_utilisateur").ValueGeneratedNever();

        builder.Property(nameof(User.Email)).HasColumnName("email_utilisateur");
        builder.Property(nameof(User.LastName)).HasColumnName("nom_utilisateur");
        builder.Property(nameof(User.FirstName)).HasColumnName("prenom_utilisateur");
        // L'application n'a pas le droit d'écrire le rôle (MPD, section 8 du script) : il ne s'attribue que depuis le serveur (SS §8).
        // À la création du profil, EF Core ne l'envoie donc pas, et la base met sa valeur par défaut, utilisateur.
        // Toute modification du rôle par le code est refusée par EF Core avant même d'atteindre la base.
        builder.Property(nameof(User.Role)).HasColumnName("role_utilisateur")
            .HasConversion(UserRoleDatabaseCodes.Table.Converter)
            .ValueGeneratedOnAdd()
            .Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        builder.Property(nameof(User.NotificationChannel)).HasColumnName("canal_notification")
            .HasConversion(NotificationChannelDatabaseCodes.Table.Converter);
        builder.Property(nameof(User.DeletionRequestedAt)).HasColumnName("date_demande_suppression");
        // L'application peut modifier le repère des suggestions, mais pas l'écrire à l'inscription (droits de walletflow_app,
        // section 8 du script) : EF Core ne l'envoie donc pas à la création du profil, où il reste vide.
        builder.Property(nameof(User.LastSuggestionMonth)).HasColumnName("dernier_mois_suggestions")
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        builder.Property(nameof(User.TermsVersion)).HasColumnName("version_cgu_acceptee");
        builder.Property(nameof(User.TermsAcceptedAt)).HasColumnName("date_acceptation_cgu");
        // L'application écrit l'identifiant Keycloak à la création du profil, mais n'a pas le droit de le changer (section 8 du
        // script) : toute modification par le code est refusée par EF Core avant même d'atteindre la base.
        builder.Property(nameof(User.KeycloakSubject)).HasColumnName("sujet_keycloak")
            .Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        // Un profil naît sans alerte de code de secours : l'application peut la modifier, mais pas l'écrire à la création.
        builder.Property(nameof(User.LastBackupCodeAlertAt)).HasColumnName("date_alerte_code_secours")
            .Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);

        // Toute écriture du compte vérifie que personne ne l'a changé depuis sa lecture, quelle que soit la colonne. Par exemple :
        // - l'effacement ne s'enregistre pas si une connexion vient d'annuler la demande de suppression ;
        // - deux changements simultanés du canal des alertes ne s'écrasent pas l'un l'autre ;
        // - le lien du support ne part pas pour un compte qu'une autre requête vient de changer.
        RowVersionConfiguration.AddRowVersion(builder);
    }
}
