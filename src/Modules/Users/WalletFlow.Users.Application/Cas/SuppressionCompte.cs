using WalletFlow.BuildingBlocks.Application;
using WalletFlow.Users.Application.Ports;

namespace WalletFlow.Users.Application.Cas;

// Suppression définitive d'un compte, dans l'ordre du §11 : fournisseur bancaire et données de chaque module,
// compte Keycloak, puis profil en dernier (RG-RGPD-02, RG-RGPD-04). Chaque étape peut être rejouée :
// en cas d'échec, le message est repris et tout recommence sans effet de bord.
public sealed class SupprimerCompte(
    IDepotUtilisateurs depot,
    IEnumerable<ISuppressionDonneesUtilisateur> modules,
    IAdministrationIdentites identites,
    IRegistreUtilisateurs registre,
    IUtilisateurCourant utilisateur,
    TimeProvider horloge)
{
    // Supprime tout ce qui concerne l'utilisateur courant ; vrai si un profil a été supprimé.
    public async Task<bool> ExecuterAsync(CancellationToken annulation)
    {
        var profil = await depot.LireCourantAsync(annulation);
        if (profil is null)
        {
            return false;
        }

        // La marque est posée avant tout effacement, par le registre : ce traitement n'a pas le sub de l'utilisateur,
        // que la politique d'écriture du profil exige. Elle est déjà posée par la demande ou par la tâche d'inactivité.
        if (!profil.SuppressionDemandee)
        {
            await registre.MarquerSuppressionAsync(utilisateur.Id.Valeur, horloge.GetUtcNow(), annulation);
        }

        foreach (var module in modules.OrderBy(m => m.Ordre))
        {
            await module.SupprimerAsync(annulation);
        }

        await identites.SupprimerCompteAsync(profil.SubKeycloak, annulation);
        await registre.SupprimerProfilAsync(utilisateur.Id.Valeur, annulation);
        return true;
    }
}
