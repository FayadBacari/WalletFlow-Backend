using Microsoft.Extensions.Options;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Users.Application.Ports;
using WalletFlow.Users.Domain;

namespace WalletFlow.Users.Application.Cas;

// Identité lue dans un jeton déjà validé.
public sealed record IdentiteJeton(string Sub, string? Email, bool EmailVerifie);

// État de l'utilisateur pour la requête en cours.
public sealed record EtatSession(IdUtilisateur IdUtilisateur, bool CguAJour, bool SuppressionDemandee);

// Retrouve ou crée le profil de l'utilisateur du jeton (RG-USR-03, RG-USR-05, RG-USR-06).
public sealed class OuvrirSession(
    IDepotUtilisateurs depot,
    IUniteDeTravailUsers unite,
    IAdministrationIdentites identites,
    IOptions<OptionsCgu> cgu,
    TimeProvider horloge)
{
    // Profil de l'utilisateur, créé s'il n'existe pas ; refusé si son adresse n'est pas confirmée.
    public async Task<Resultat<EtatSession>> ExecuterAsync(IdentiteJeton identite, CancellationToken annulation)
    {
        if (!identite.EmailVerifie)
        {
            return Erreur.Interdit("email-non-verifie", "Confirmez votre adresse e-mail pour utiliser l'application.");
        }

        var maintenant = horloge.GetUtcNow();
        var utilisateur = await depot.LireCourantAsync(annulation);
        if (utilisateur is null)
        {
            var creation = await CreerAsync(identite, maintenant, annulation);
            if (!creation.EstSucces)
            {
                return creation.Erreur!;
            }

            utilisateur = creation.Valeur;
        }
        else if (utilisateur.EnregistrerVisite(identite.Email ?? string.Empty, maintenant))
        {
            await unite.ValiderAsync(annulation);
        }

        return new EtatSession(
            utilisateur.IdUtilisateur,
            !utilisateur.DoitAccepterCgu(cgu.Value.VersionCourante),
            utilisateur.SuppressionDemandee);
    }

    // Crée le profil à la première visite. Un jeton d'accès reste valide quelques minutes après la suppression du
    // compte (RG-RGPD-02) : sans demander à Keycloak si le compte existe encore, il recréerait un profil que plus
    // personne ne pourrait ouvrir. Le profil est effacé après le compte Keycloak, donc un profil absent et un compte
    // présent désignent bien un nouvel utilisateur.
    private async Task<Resultat<Utilisateur>> CreerAsync(IdentiteJeton identite, DateTimeOffset maintenant, CancellationToken annulation)
    {
        var creation = Utilisateur.Creer(new IdUtilisateur(Identifiants.Nouveau(horloge)), identite.Sub, identite.Email ?? string.Empty, maintenant);
        if (!creation.EstSucces)
        {
            return creation;
        }

        // Lecture validée avant l'appel : aucune transaction ne reste ouverte pendant que Keycloak répond.
        await unite.ValiderAsync(annulation);
        try
        {
            if (!await identites.CompteExisteAsync(identite.Sub, annulation))
            {
                return Erreur.Interdit("compte-supprime", "Ce compte a été supprimé.");
            }
        }
        catch (ServiceExterneIndisponibleException)
        {
            return Erreur.Indisponible("compte-non-verifiable", "Votre compte ne peut pas être ouvert pour le moment. Réessayez dans quelques minutes.");
        }

        await depot.CreerSiAbsentAsync(creation.Valeur, annulation);
        await unite.ValiderAsync(annulation);
        return await depot.LireCourantAsync(annulation) is { } utilisateur
            ? utilisateur
            : Erreur.Interdit("profil-indisponible", "Le profil n'a pas pu être créé.");
    }
}
