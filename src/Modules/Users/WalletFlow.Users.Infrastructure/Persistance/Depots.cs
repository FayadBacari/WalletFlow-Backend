using Microsoft.EntityFrameworkCore;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Users.Application.Ports;
using WalletFlow.Users.Contracts;
using WalletFlow.Users.Domain;
using Wolverine.EntityFrameworkCore;

namespace WalletFlow.Users.Infrastructure.Persistance;

// Transaction du module Users.
public sealed class UniteDeTravailUsers(UsersDbContext contexte, IDbContextOutbox<UsersDbContext> outbox, IUtilisateurCourant utilisateur)
    : UniteDeTravail<UsersDbContext>(contexte, outbox, utilisateur), IUniteDeTravailUsers;

// Profils de l'utilisateur courant.
public sealed class DepotUtilisateurs(UniteDeTravailUsers unite) : IDepotUtilisateurs
{
    // Profil courant (filtre global + RLS).
    public async Task<Utilisateur?> LireCourantAsync(CancellationToken annulation)
    {
        var contexte = await unite.ContexteAsync(annulation);
        return await contexte.Utilisateurs.SingleOrDefaultAsync(annulation);
    }

    // Insertion qui ne fait rien si le profil vient d'être créé par une requête concurrente.
    public async Task CreerSiAbsentAsync(Utilisateur utilisateur, CancellationToken annulation)
    {
        var contexte = await unite.ContexteAsync(annulation);
        await contexte.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO users.utilisateur (id_utilisateur, sub_keycloak, email, alertes_email, cree_le, derniere_connexion_le)
            VALUES ({utilisateur.IdUtilisateur.Valeur}, {utilisateur.SubKeycloak}, {utilisateur.Email}, {utilisateur.AlertesEmail},
                    {utilisateur.CreeLe}, {utilisateur.DerniereConnexionLe})
            ON CONFLICT (sub_keycloak) DO NOTHING
            """,
            annulation);
    }
}

// Coordonnées de l'utilisateur courant, pour l'envoi des alertes.
public sealed class LecteurContacts(DepotUtilisateurs depot) : ILecteurContacts
{
    // Adresse e-mail et préférence d'envoi, ou null si le profil n'existe plus.
    public async Task<ContactUtilisateur?> LireAsync(CancellationToken annulation)
    {
        var utilisateur = await depot.LireCourantAsync(annulation);
        return utilisateur is null || utilisateur.SuppressionDemandee
            ? null
            : new ContactUtilisateur(utilisateur.Email, utilisateur.AlertesEmail);
    }
}

// Section « profil » de l'export RGPD.
public sealed class ExportProfil(DepotUtilisateurs depot) : IExportDonneesUtilisateur
{
    public string Section => "profil";

    // Données du profil courant.
    public async Task<object> ExporterAsync(CancellationToken annulation)
    {
        var u = await depot.LireCourantAsync(annulation);
        return u is null
            ? new { }
            : new
            {
                id = u.IdUtilisateur.Valeur,
                email = u.Email,
                version_cgu = u.VersionCgu,
                cgu_acceptees_le = u.CguAccepteesLe,
                alertes_email = u.AlertesEmail,
                cree_le = u.CreeLe,
                derniere_connexion_le = u.DerniereConnexionLe,
            };
    }
}
