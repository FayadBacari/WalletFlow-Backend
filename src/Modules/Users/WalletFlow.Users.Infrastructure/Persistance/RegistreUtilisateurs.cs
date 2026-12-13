using Npgsql;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;
using WalletFlow.Users.Application.Ports;

namespace WalletFlow.Users.Infrastructure.Persistance;

// Parcours de tous les profils avec le rôle walletflow_systeme, limité par ses droits (MPD) à la lecture,
// à la marque d'inactivité et à la suppression du profil.
public sealed class RegistreUtilisateurs(SourceDonneesSysteme source) : IRegistreUtilisateurs
{
    private const int Lot = 1000;

    // Inactifs à prévenir.
    public Task<IReadOnlyList<Guid>> LireAPrevenirAsync(DateTimeOffset limite, CancellationToken annulation) =>
        LireIdentifiantsAsync(
            "SELECT id_utilisateur FROM users.utilisateur WHERE derniere_connexion_le < $1 AND inactivite_signalee_le IS NULL AND suppression_demandee_le IS NULL ORDER BY id_utilisateur LIMIT " + Lot,
            annulation,
            limite);

    // Marque l'avertissement d'inactivité.
    public async Task MarquerPrevenuAsync(Guid idUtilisateur, DateTimeOffset maintenant, CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand(
            "UPDATE users.utilisateur SET inactivite_signalee_le = $2 WHERE id_utilisateur = $1");
        commande.Parameters.AddWithValue(idUtilisateur);
        commande.Parameters.AddWithValue(maintenant);
        await commande.ExecuteNonQueryAsync(annulation);
    }

    // Inactifs prévenus depuis assez longtemps, pas encore marqués pour suppression.
    public Task<IReadOnlyList<Guid>> LireASupprimerAsync(DateTimeOffset limite, DateTimeOffset prevenusAvant, CancellationToken annulation) =>
        LireIdentifiantsAsync(
            "SELECT id_utilisateur FROM users.utilisateur WHERE derniere_connexion_le < $1 AND inactivite_signalee_le <= $2 AND suppression_demandee_le IS NULL ORDER BY id_utilisateur LIMIT " + Lot,
            annulation,
            limite,
            prevenusAvant);

    // Pose la marque de suppression si elle manque.
    public async Task<bool> MarquerSuppressionAsync(Guid idUtilisateur, DateTimeOffset maintenant, CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand(
            "UPDATE users.utilisateur SET suppression_demandee_le = $2 WHERE id_utilisateur = $1 AND suppression_demandee_le IS NULL");
        commande.Parameters.AddWithValue(idUtilisateur);
        commande.Parameters.AddWithValue(maintenant);
        return await commande.ExecuteNonQueryAsync(annulation) == 1;
    }

    // Suppressions demandées qui n'ont pas abouti.
    public Task<IReadOnlyList<Guid>> LireSuppressionsEnSouffranceAsync(DateTimeOffset avant, CancellationToken annulation) =>
        LireIdentifiantsAsync(
            "SELECT id_utilisateur FROM users.utilisateur WHERE suppression_demandee_le < $1 ORDER BY id_utilisateur LIMIT " + Lot,
            annulation,
            avant);

    // Supprime le profil.
    public async Task SupprimerProfilAsync(Guid idUtilisateur, CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand("DELETE FROM users.utilisateur WHERE id_utilisateur = $1");
        commande.Parameters.AddWithValue(idUtilisateur);
        await commande.ExecuteNonQueryAsync(annulation);
    }

    // Exécute une requête qui renvoie des identifiants.
    private async Task<IReadOnlyList<Guid>> LireIdentifiantsAsync(string sql, CancellationToken annulation, params object[] parametres)
    {
#pragma warning disable CA2100 // Textes constants de cette classe, valeurs toujours paramétrées.
        await using var commande = source.Source.CreateCommand(sql);
#pragma warning restore CA2100
        foreach (var parametre in parametres)
        {
            commande.Parameters.Add(new NpgsqlParameter { Value = parametre });
        }

        var ids = new List<Guid>();
        await using var lecteur = await commande.ExecuteReaderAsync(annulation);
        while (await lecteur.ReadAsync(annulation))
        {
            ids.Add(lecteur.GetGuid(0));
        }

        return ids;
    }
}
