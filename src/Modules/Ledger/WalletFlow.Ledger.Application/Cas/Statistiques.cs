using System.Globalization;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Ledger.Application.Ports;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.Application.Cas;

// Période, devise et comptes demandés pour le graphique.
public sealed record FiltreStatistiques(string? Mois, DateOnly? Debut, DateOnly? Fin, string? Devise, IReadOnlyList<Guid>? Comptes);

// Ligne du graphique : total d'une catégorie, sa part (null si elle n'entre pas dans la répartition), ses paiements.
public sealed record LigneStatistique(
    Guid IdCategorie,
    string Nom,
    string Couleur,
    decimal Total,
    decimal? Part,
    int Nombre,
    int NombreEnAttente);

// Graphique des dépenses d'une période (RG-STA-01 à RG-STA-06).
public sealed record RepartitionDto(DateOnly Debut, DateOnly Fin, string Devise, decimal Total, IReadOnlyList<LigneStatistique> Categories);

// Total d'un mois (RG-STA-07).
public sealed record MoisDto(int Annee, int Mois, decimal Total, decimal Debits, decimal Credits, int Nombre);

// Évolution d'une catégorie sur les 12 derniers mois.
public sealed record EvolutionDto(Guid IdCategorie, string Devise, IReadOnlyList<MoisDto> Mois);

// Graphique des dépenses (RG-STA-01 à RG-STA-07, RG-CAT-08).
public sealed class Statistiques(IDepotLedger depot, IRequetesLedger requetes, TimeProvider horloge)
{
    // Durée maximale d'une période libre (RG-STA-02).
    public const int MoisMax = 24;

    // Dernière année acceptée : au-delà, les calculs de dates (une période de 24 mois) sortiraient du calendrier.
    public const int AnneeMax = 9997;

    // Total par catégorie de premier niveau ; n'y figurent ni les catégories exclues des dépenses, ni celles dont
    // le total est nul ou négatif (RG-STA-03) : elles restent visibles dans le détail.
    public async Task<Resultat<RepartitionDto>> RepartitionAsync(FiltreStatistiques filtre, CancellationToken annulation)
    {
        var criteres = Criteres(filtre);
        if (!criteres.EstSucces)
        {
            return criteres.Erreur!;
        }

        var categories = await depot.LireCategoriesAsync(annulation);
        var parId = categories.ToDictionary(c => c.IdCategorie);
        var exclues = GestionCategories.HorsDepenses(categories);
        var sommes = await requetes.SommesParCategorieAsync(criteres.Valeur, annulation);
        var lignes = sommes
            .Where(s => parId.ContainsKey(s.IdCategorie) && !exclues.Contains(s.IdCategorie))
            .GroupBy(s => parId[s.IdCategorie].IdParent ?? s.IdCategorie)
            .Select(g => Ligne(parId[g.Key], g.ToList()))
            .Where(l => l.Total > 0)
            .ToList();
        return Repartir(criteres.Valeur, lignes);
    }

    // Détail d'une catégorie de premier niveau : ses sous-catégories et ses paiements directs (RG-STA-01).
    public async Task<Resultat<RepartitionDto>> DetailAsync(Guid idCategorie, FiltreStatistiques filtre, CancellationToken annulation)
    {
        var criteres = Criteres(filtre);
        if (!criteres.EstSucces)
        {
            return criteres.Erreur!;
        }

        var categories = await depot.LireCategoriesAsync(annulation);
        var categorie = categories.FirstOrDefault(c => c.IdCategorie == idCategorie);
        if (categorie is null || categorie.IdParent is not null)
        {
            return Erreur.Introuvable("categorie-introuvable", "Catégorie de premier niveau introuvable.");
        }

        var parId = categories.ToDictionary(c => c.IdCategorie);
        var sommes = await requetes.SommesParCategorieAsync(criteres.Valeur, annulation);
        var lignes = sommes
            .Where(s => s.IdCategorie == idCategorie || (parId.TryGetValue(s.IdCategorie, out var c) && c.IdParent == idCategorie))
            .Select(s => Ligne(parId[s.IdCategorie], [s]))
            .ToList();
        return Repartir(criteres.Valeur, lignes);
    }

    // Total mois par mois sur les 12 derniers mois d'une catégorie, sous-catégories comprises (RG-STA-07).
    public async Task<Resultat<EvolutionDto>> EvolutionAsync(Guid idCategorie, string? devise, IReadOnlyList<Guid>? comptes, CancellationToken annulation)
    {
        var categories = await depot.LireCategoriesAsync(annulation);
        var categorie = categories.FirstOrDefault(c => c.IdCategorie == idCategorie);
        if (categorie is null)
        {
            return Erreur.Introuvable("categorie-introuvable", "Catégorie introuvable.");
        }

        if (!LireDevise(devise, out var choisie))
        {
            return DeviseInvalide();
        }

        var aujourdhui = DatesParis.Jour(horloge.GetUtcNow());
        var debut = new DateOnly(aujourdhui.Year, aujourdhui.Month, 1).AddMonths(-11);
        var fin = new DateOnly(aujourdhui.Year, aujourdhui.Month, 1).AddMonths(1).AddDays(-1);
        var ids = categories.Where(c => c.IdCategorie == idCategorie || c.IdParent == idCategorie).Select(c => c.IdCategorie).ToList();
        var sommes = (await requetes.SommesParMoisAsync(new CriteresStatistiques(debut, fin, choisie, Comptes(comptes)), ids, annulation))
            .ToDictionary(s => (s.Annee, s.Mois));
        var aClasser = string.Equals(categorie.CodeSysteme, CodesSysteme.AClasser, StringComparison.Ordinal);
        var mois = Enumerable.Range(0, 12).Select(i =>
        {
            var m = debut.AddMonths(i);
            var s = sommes.GetValueOrDefault((m.Year, m.Month)) ?? new SommeMois(m.Year, m.Month, 0, 0, 0);
            return new MoisDto(m.Year, m.Month, Total(s.Debits, s.Credits, aClasser), s.Debits, s.Credits, s.Nombre);
        }).ToList();
        return new EvolutionDto(idCategorie, choisie.Code, mois);
    }

    // Total d'une catégorie : débits moins crédits, débits seuls pour « À classer » (RG-STA-03).
    public static decimal Total(decimal debits, decimal credits, bool aClasser) => aClasser ? debits : debits - credits;

    // Ligne d'une catégorie à partir de ses sommes (elle-même et ses sous-catégories).
    private static LigneStatistique Ligne(Categorie categorie, IReadOnlyList<SommeCategorie> sommes) => new(
        categorie.IdCategorie,
        categorie.Nom,
        categorie.Couleur,
        Total(sommes.Sum(s => s.Debits), sommes.Sum(s => s.Credits), string.Equals(categorie.CodeSysteme, CodesSysteme.AClasser, StringComparison.Ordinal)),
        null,
        sommes.Sum(s => s.Nombre),
        sommes.Sum(s => s.NombreEnAttente));

    // Parts des catégories au total positif ; dans le détail, les autres sont présentes sans part (RG-STA-03).
    private static RepartitionDto Repartir(CriteresStatistiques criteres, List<LigneStatistique> lignes)
    {
        var total = lignes.Where(l => l.Total > 0).Sum(l => l.Total);
        var avecParts = lignes
            .Select(l => l.Total > 0 && total > 0 ? l with { Part = Math.Round(l.Total / total, 4, MidpointRounding.ToEven) } : l)
            .OrderByDescending(l => l.Total)
            .ThenBy(l => l.Nom, StringComparer.Ordinal)
            .ToList();
        return new RepartitionDto(criteres.Debut, criteres.Fin, criteres.Devise.Code, total, avecParts);
    }

    // Critères vérifiés : mois (AAAA-MM), ou période libre de 24 mois au plus, ou mois en cours ; devise en euros par défaut.
    private Resultat<CriteresStatistiques> Criteres(FiltreStatistiques filtre)
    {
        if (!LireDevise(filtre.Devise, out var devise))
        {
            return DeviseInvalide();
        }

        DateOnly debut;
        DateOnly fin;
        if (filtre.Mois is not null)
        {
            if (filtre.Debut is not null || filtre.Fin is not null)
            {
                return Erreur.Validation("periode-invalide", "Indiquez un mois (AAAA-MM) ou une période, pas les deux.");
            }

            if (!DateOnly.TryParseExact(filtre.Mois + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out debut)
                || debut.Year > AnneeMax)
            {
                return Erreur.Validation("periode-invalide", "Le mois s'écrit AAAA-MM, par exemple 2026-12.");
            }

            fin = debut.AddMonths(1).AddDays(-1);
        }
        else if (filtre.Debut is { } d && filtre.Fin is { } f)
        {
            if (d.Year > AnneeMax || f.Year > AnneeMax)
            {
                return Erreur.Validation("periode-invalide", $"Les dates vont jusqu'à l'an {AnneeMax}.");
            }

            if (f < d || f >= d.AddMonths(MoisMax))
            {
                return Erreur.Validation("periode-invalide", $"La période va du début à la fin et dure {MoisMax} mois au plus.");
            }

            (debut, fin) = (d, f);
        }
        else if (filtre.Debut is null && filtre.Fin is null)
        {
            var aujourdhui = DatesParis.Jour(horloge.GetUtcNow());
            debut = new DateOnly(aujourdhui.Year, aujourdhui.Month, 1);
            fin = debut.AddMonths(1).AddDays(-1);
        }
        else
        {
            return Erreur.Validation("periode-invalide", "Une période a un début et une fin.");
        }

        return new CriteresStatistiques(debut, fin, devise, Comptes(filtre.Comptes));
    }

    // Devise demandée, en euros par défaut.
    private static bool LireDevise(string? code, out Devise devise)
    {
        if (code is null)
        {
            devise = Devise.Euro;
            return true;
        }

        return Devise.TryDepuis(code, out devise);
    }

    // Comptes demandés, ou null pour tous.
    private static List<Guid>? Comptes(IReadOnlyList<Guid>? comptes) => comptes is { Count: > 0 } ? comptes.Distinct().ToList() : null;

    // Devise refusée.
    private static Erreur DeviseInvalide() => Erreur.Validation("devise-invalide", "La devise est un code ISO 4217 de trois lettres.");
}
