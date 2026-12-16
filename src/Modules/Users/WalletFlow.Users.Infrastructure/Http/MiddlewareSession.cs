using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using WalletFlow.BuildingBlocks.Infrastructure.Utilisateurs;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.Users.Application.Cas;

namespace WalletFlow.Users.Infrastructure.Http;

// Après validation du jeton : retrouve ou crée le profil (RG-USR-06), pose l'utilisateur courant de la requête,
// refuse les comptes en cours de suppression et ceux qui n'ont pas accepté les CGU en vigueur (RG-USR-05).
public sealed class MiddlewareSession(RequestDelegate suivant)
{
    // Traite une requête.
    public async Task InvokeAsync(HttpContext http, IServiceScopeFactory portees, UtilisateurCourant courant, JournalSecurite journal)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            await suivant(http);
            return;
        }

        var sub = http.User.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(sub))
        {
            await RefuserAsync(http, journal, null, Erreur.Interdit("jeton-invalide", "Le jeton ne désigne pas d'utilisateur."));
            return;
        }

        var identite = new IdentiteJeton(
            sub,
            http.User.FindFirstValue("email"),
            string.Equals(http.User.FindFirstValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase));

        // Portée séparée : la transaction de lecture du profil se termine avant le reste de la requête.
        Resultat<EtatSession> etat;
        await using (var portee = portees.CreateAsyncScope())
        {
            portee.ServiceProvider.GetRequiredService<UtilisateurCourant>().DefinirSub(sub);
            etat = await portee.ServiceProvider.GetRequiredService<OuvrirSession>().ExecuterAsync(identite, http.RequestAborted);
        }

        if (!etat.EstSucces)
        {
            await RefuserAsync(http, journal, null, etat.Erreur!);
            return;
        }

        courant.DefinirSub(sub);
        courant.DefinirId(etat.Valeur.IdUtilisateur);
        var idUtilisateur = etat.Valeur.IdUtilisateur.Valeur;

        if (etat.Valeur.SuppressionDemandee)
        {
            await RefuserAsync(http, journal, idUtilisateur, Erreur.Interdit("suppression-en-cours", "La suppression de ce compte est en cours."));
            return;
        }

        if (!etat.Valeur.CguAJour && http.GetEndpoint()?.Metadata.GetMetadata<AutoriseSansCgu>() is null)
        {
            await ResultatsHttp.Probleme(Erreur.Interdit(
                    "cgu-a-accepter",
                    "Acceptez les conditions générales en vigueur pour continuer."))
                .ExecuteAsync(http);
            return;
        }

        await suivant(http);
    }

    // Écrit le refus ; un accès interdit est noté au journal de sécurité, une panne de Keycloak n'en est pas un.
    private static async Task RefuserAsync(HttpContext http, JournalSecurite journal, Guid? idUtilisateur, Erreur erreur)
    {
        if (erreur.Nature == NatureErreur.Interdit)
        {
            journal.AccesRefuse(idUtilisateur, erreur.Code);
        }

        await ResultatsHttp.Probleme(erreur).ExecuteAsync(http);
    }
}
