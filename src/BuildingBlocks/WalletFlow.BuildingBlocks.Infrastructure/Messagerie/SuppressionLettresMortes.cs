using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Persistance;

namespace WalletFlow.BuildingBlocks.Infrastructure.Messagerie;

// Suppression du compte (RG-RGPD-02, §11) : les messages en échec de l'utilisateur partent avec ses données.
// Un message qui le concerne porte son identifiant dans son corps (IMessageUtilisateur) ; ils expirent de
// toute façon au bout de 30 jours.
public sealed class SuppressionLettresMortes(SourceDonneesApi source, IUtilisateurCourant utilisateur) : ISuppressionDonneesUtilisateur
{
    // Après tous les modules, dont les messages en échec pourraient encore arriver ici.
    public int Ordre => 90;

    // Supprime les messages en échec dont le corps contient l'identifiant de l'utilisateur.
    public async Task SupprimerAsync(CancellationToken annulation)
    {
        await using var commande = source.Source.CreateCommand(
            "DELETE FROM wolverine.wolverine_dead_letters WHERE position(convert_to($1, 'UTF8') IN body) > 0");
        commande.Parameters.AddWithValue(utilisateur.Id.Valeur.ToString("D"));
        await commande.ExecuteNonQueryAsync(annulation);
    }
}
