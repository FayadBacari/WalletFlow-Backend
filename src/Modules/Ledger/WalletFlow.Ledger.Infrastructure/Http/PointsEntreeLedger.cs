using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using WalletFlow.BuildingBlocks.Infrastructure.Http;
using WalletFlow.Ledger.Application.Cas;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.Infrastructure.Http;

// Points d'entrée des catégories, des paiements, des règles et du graphique.
public static class PointsEntreeLedger
{
    // Déclare les routes du module.
    public static void Mapper(IEndpointRouteBuilder routes)
    {
        var categories = routes.MapGroup("/v1/categories").WithTags("Catégories");
        categories.MapGet(string.Empty, async (GestionCategories cas, CancellationToken a) => TypedResults.Ok(await cas.ListerAsync(a)));
        categories.MapPost(string.Empty, CreerCategorieAsync).AvecValidation<CategorieRequete>();
        categories.MapPut("/{id:guid}", ModifierCategorieAsync).AvecValidation<CategorieRequete>();
        categories.MapDelete("/{id:guid}", SupprimerCategorieAsync);

        var paiements = routes.MapGroup("/v1/paiements").WithTags("Paiements");
        paiements.MapGet(string.Empty, ListerPaiementsAsync);
        paiements.MapGet("/{id:guid}", async (Guid id, GestionPaiements cas, CancellationToken a) => (await cas.LireAsync(id, a)).EnHttp(p => TypedResults.Ok(p)));
        paiements.MapPut("/{id:guid}/categorie", ChoisirCategorieAsync).AvecValidation<ChoixCategorieRequete>();
        paiements.MapDelete("/{id:guid}/categorie", async (Guid id, GestionPaiements cas, CancellationToken a) => (await cas.AnnulerChoixAsync(id, a)).EnHttp(p => TypedResults.Ok(p)));

        var regles = routes.MapGroup("/v1/regles").WithTags("Règles de classement");
        regles.MapGet(string.Empty, async (GestionRegles cas, CancellationToken a) => TypedResults.Ok(await cas.ListerAsync(a)));
        regles.MapDelete("/{id:guid}", async (Guid id, GestionRegles cas, CancellationToken a) => (await cas.SupprimerAsync(id, a)).EnHttp(TypedResults.NoContent));

        var statistiques = routes.MapGroup("/v1/statistiques").WithTags("Graphique des dépenses");
        statistiques.MapGet("/repartition", RepartitionAsync);
        statistiques.MapGet("/categories/{id:guid}", DetailAsync);
        statistiques.MapGet("/categories/{id:guid}/evolution", EvolutionAsync);
    }

    // POST /v1/categories (RG-CAT-03, RG-CAT-04, RG-CAT-06).
    private static async Task<Results<Created<CategorieDto>, ProblemHttpResult>> CreerCategorieAsync(CategorieRequete requete, GestionCategories cas, CancellationToken annulation) =>
        (await cas.CreerAsync(requete, annulation)).EnHttp(c => TypedResults.Created($"/v1/categories/{c.Id}", c));

    // PUT /v1/categories/{id} : nom, couleur et parent (RG-CAT-05).
    private static async Task<Results<Ok<CategorieDto>, ProblemHttpResult>> ModifierCategorieAsync(Guid id, CategorieRequete requete, GestionCategories cas, CancellationToken annulation) =>
        (await cas.ModifierAsync(id, requete, annulation)).EnHttp(c => TypedResults.Ok(c));

    // DELETE /v1/categories/{id}?remplacement=… (RG-CAT-07).
    private static async Task<Results<NoContent, ProblemHttpResult>> SupprimerCategorieAsync(Guid id, [FromQuery] Guid? remplacement, GestionCategories cas, CancellationToken annulation) =>
        (await cas.SupprimerAsync(id, remplacement, annulation)).EnHttp(TypedResults.NoContent);

    // GET /v1/paiements : filtres et pagination par curseur.
    private static async Task<Results<Ok<PagePaiementsDto>, ProblemHttpResult>> ListerPaiementsAsync(
        [FromQuery] DateOnly? debut,
        [FromQuery] DateOnly? fin,
        [FromQuery] Guid? categorie,
        [FromQuery] bool? avecSousCategories,
        [FromQuery] Guid[]? comptes,
        [FromQuery] StatutPaiement? statut,
        [FromQuery] string? apres,
        [FromQuery] int? taille,
        GestionPaiements cas,
        CancellationToken annulation) =>
        (await cas.ListerAsync(new FiltrePaiements(debut, fin, categorie, avecSousCategories, comptes, statut, apres, taille), annulation))
            .EnHttp(p => TypedResults.Ok(p));

    // PUT /v1/paiements/{id}/categorie (RG-CLA-02, RG-CLA-03).
    private static async Task<Results<Ok<PaiementDto>, ProblemHttpResult>> ChoisirCategorieAsync(Guid id, ChoixCategorieRequete requete, GestionPaiements cas, CancellationToken annulation) =>
        (await cas.ChoisirCategorieAsync(id, requete, annulation)).EnHttp(p => TypedResults.Ok(p));

    // GET /v1/statistiques/repartition (RG-STA-01 à RG-STA-06).
    private static async Task<Results<Ok<RepartitionDto>, ProblemHttpResult>> RepartitionAsync(
        [FromQuery] string? mois,
        [FromQuery] DateOnly? debut,
        [FromQuery] DateOnly? fin,
        [FromQuery] string? devise,
        [FromQuery] Guid[]? comptes,
        Statistiques cas,
        CancellationToken annulation) =>
        (await cas.RepartitionAsync(new FiltreStatistiques(mois, debut, fin, devise, comptes), annulation)).EnHttp(r => TypedResults.Ok(r));

    // GET /v1/statistiques/categories/{id} : sous-catégories d'une catégorie de premier niveau.
    private static async Task<Results<Ok<RepartitionDto>, ProblemHttpResult>> DetailAsync(
        Guid id,
        [FromQuery] string? mois,
        [FromQuery] DateOnly? debut,
        [FromQuery] DateOnly? fin,
        [FromQuery] string? devise,
        [FromQuery] Guid[]? comptes,
        Statistiques cas,
        CancellationToken annulation) =>
        (await cas.DetailAsync(id, new FiltreStatistiques(mois, debut, fin, devise, comptes), annulation)).EnHttp(r => TypedResults.Ok(r));

    // GET /v1/statistiques/categories/{id}/evolution (RG-STA-07).
    private static async Task<Results<Ok<EvolutionDto>, ProblemHttpResult>> EvolutionAsync(Guid id, [FromQuery] string? devise, [FromQuery] Guid[]? comptes, Statistiques cas, CancellationToken annulation) =>
        (await cas.EvolutionAsync(id, devise, comptes, annulation)).EnHttp(e => TypedResults.Ok(e));
}
