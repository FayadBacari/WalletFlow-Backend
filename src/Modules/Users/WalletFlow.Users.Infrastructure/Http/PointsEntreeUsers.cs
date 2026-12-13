using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.BuildingBlocks.Infrastructure.Journal;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.Users.Application.Cas;

namespace WalletFlow.Users.Infrastructure.Http;

// Points d'entrée du profil (/v1/me).
public static class PointsEntreeUsers
{
    // Déclare les routes du module.
    public static void Mapper(IEndpointRouteBuilder routes)
    {
        var me = routes.MapGroup("/v1/me").WithTags("Profil");

        me.MapGet(string.Empty, LireAsync).WithMetadata(AutoriseSansCgu.Instance);
        me.MapPost("/cgu", AccepterCguAsync).AvecValidation<AccepterCguRequete>().WithMetadata(AutoriseSansCgu.Instance);
        me.MapPut("/preferences", ModifierPreferencesAsync).AvecValidation<PreferencesRequete>();
        me.MapDelete(string.Empty, SupprimerAsync)
            .Produces(StatusCodes.Status202Accepted)
            .RequireRateLimiting(LimitesDebit.Couteuse)
            .WithMetadata(AutoriseSansCgu.Instance);
        me.MapGet("/export", ExporterAsync)
            .RequireRateLimiting(LimitesDebit.Couteuse)
            .WithMetadata(AutoriseSansCgu.Instance);
    }

    // GET /v1/me : profil de l'utilisateur.
    private static async Task<Results<Ok<ProfilDto>, ProblemHttpResult>> LireAsync(GestionProfil profil, CancellationToken annulation) =>
        (await profil.LireAsync(annulation)).EnHttp(p => TypedResults.Ok(p));

    // POST /v1/me/cgu : acceptation des CGU en vigueur (RG-USR-05).
    private static async Task<Results<NoContent, ProblemHttpResult>> AccepterCguAsync(AccepterCguRequete requete, GestionProfil profil, CancellationToken annulation) =>
        (await profil.AccepterCguAsync(requete, annulation)).EnHttp(TypedResults.NoContent);

    // PUT /v1/me/preferences : envoi des alertes par e-mail (RG-ALE-08).
    private static async Task<Results<NoContent, ProblemHttpResult>> ModifierPreferencesAsync(PreferencesRequete requete, GestionProfil profil, CancellationToken annulation) =>
        (await profil.ModifierPreferencesAsync(requete, annulation)).EnHttp(TypedResults.NoContent);

    // DELETE /v1/me : suppression du compte, authentification de moins de 5 minutes (RG-RGPD-02).
    private static async Task<Results<StatusCodeHttpResult, ProblemHttpResult>> SupprimerAsync(
        ClaimsPrincipal jeton,
        GestionProfil profil,
        IUtilisateurCourant utilisateur,
        JournalSecurite journal,
        CancellationToken annulation)
    {
        var resultat = long.TryParse(jeton.FindFirstValue("auth_time"), NumberStyles.None, CultureInfo.InvariantCulture, out var secondes)
            ? await profil.DemanderSuppressionAsync(DateTimeOffset.FromUnixTimeSeconds(secondes), annulation)
            : Resultat.Echec(Erreur.Interdit("authentification-trop-ancienne", "Reconnectez-vous pour confirmer la suppression de votre compte."));
        if (resultat.EstSucces)
        {
            journal.SuppressionCompteDemandee(utilisateur.Id.Valeur, "utilisateur");
        }
        else if (resultat.Erreur?.Nature == NatureErreur.Interdit)
        {
            journal.AccesRefuse(utilisateur.Id.Valeur, resultat.Erreur.Code);
        }

        return resultat.EnHttp(() => TypedResults.StatusCode(StatusCodes.Status202Accepted));
    }

    // GET /v1/me/export : toutes les données de l'utilisateur dans un fichier (RG-RGPD-01).
    private static async Task<Ok<IReadOnlyDictionary<string, object>>> ExporterAsync(ExporterDonnees export, HttpContext http, CancellationToken annulation)
    {
        var donnees = await export.ExecuterAsync(annulation);
        http.Response.Headers.ContentDisposition = "attachment; filename=\"walletflow-export.json\"";
        return TypedResults.Ok(donnees);
    }
}
