using Microsoft.Extensions.Options;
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
            var creation = Utilisateur.Creer(new IdUtilisateur(Identifiants.Nouveau(horloge)), identite.Sub, identite.Email ?? string.Empty, maintenant);
            if (!creation.EstSucces)
            {
                return creation.Erreur!;
            }

            await depot.CreerSiAbsentAsync(creation.Valeur, annulation);
            await unite.ValiderAsync(annulation);
            utilisateur = await depot.LireCourantAsync(annulation);
            if (utilisateur is null)
            {
                return Erreur.Interdit("profil-indisponible", "Le profil n'a pas pu être créé.");
            }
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
}
