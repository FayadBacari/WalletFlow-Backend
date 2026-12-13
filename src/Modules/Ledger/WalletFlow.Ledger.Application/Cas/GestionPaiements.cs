using System.Globalization;
using FluentValidation;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Ledger.Application.Ports;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.Application.Cas;

// Paiement affiché.
public sealed record PaiementDto(
    Guid Id,
    Guid IdCompte,
    DateOnly DateOperation,
    decimal Montant,
    string Devise,
    string Libelle,
    string? NomMarchand,
    decimal? MontantOrigine,
    string? DeviseOrigine,
    StatutPaiement Statut,
    Guid IdCategorie,
    SourceCategorie SourceCategorie,
    bool RegleProposable);

// Page de paiements ; Suivant est le curseur de la page suivante, null à la fin.
public sealed record PagePaiementsDto(IReadOnlyList<PaiementDto> Elements, string? Suivant);

// Filtres de la liste des paiements.
public sealed record FiltrePaiements(
    DateOnly? Debut,
    DateOnly? Fin,
    Guid? Categorie,
    bool? AvecSousCategories,
    IReadOnlyList<Guid>? Comptes,
    StatutPaiement? Statut,
    string? Apres,
    int? Taille);

// Nouvelle catégorie d'un paiement, éventuellement appliquée aux paiements similaires (RG-CLA-02, RG-CLA-03).
// Les deux champs sont obligatoires : un champ absent ne prend pas de valeur par défaut.
public sealed record ChoixCategorieRequete(Guid? IdCategorie, bool? AppliquerAuxSimilaires);

// Validation du choix de catégorie.
public sealed class ValidationChoixCategorie : AbstractValidator<ChoixCategorieRequete>
{
    // Règles de la requête.
    public ValidationChoixCategorie()
    {
        RuleFor(r => r.IdCategorie).Must(id => id is { } valeur && valeur != Guid.Empty)
            .WithErrorCode("categorie-requise").WithMessage("Choisissez une catégorie.");
        RuleFor(r => r.AppliquerAuxSimilaires).NotNull()
            .WithErrorCode("appliquer-aux-similaires-requis").WithMessage("Indiquez si le choix s'applique aux paiements similaires.");
    }
}

// Paiements de l'utilisateur et leur classement (RG-SYN-07, RG-CLA-01 à RG-CLA-05, RG-STA-01).
public sealed class GestionPaiements(
    IDepotLedger depot,
    IRequetesLedger requetes,
    IUniteDeTravailLedger unite,
    TimeProvider horloge)
{
    // Taille de page par défaut et maximale.
    public const int TailleParDefaut = 50;
    public const int TailleMax = 200;

    // Page de paiements, du plus récent au plus ancien ; une catégorie de premier niveau inclut ses sous-catégories.
    public async Task<Resultat<PagePaiementsDto>> ListerAsync(FiltrePaiements filtre, CancellationToken annulation)
    {
        var taille = filtre.Taille ?? TailleParDefaut;
        if (taille is < 1 or > TailleMax)
        {
            return Erreur.Validation("taille-invalide", $"La taille de page va de 1 à {TailleMax}.");
        }

        if (filtre.Statut is { } statut && !Enum.IsDefined(statut))
        {
            return Erreur.Validation("statut-invalide", "Le statut est EnAttente ou Comptabilise.");
        }

        if (filtre.Debut > filtre.Fin)
        {
            return Erreur.Validation("periode-invalide", "La date de début précède la date de fin.");
        }

        (DateOnly, Guid)? apres = null;
        if (filtre.Apres is not null)
        {
            if (LireCurseur(filtre.Apres) is not { } curseur)
            {
                return Erreur.Validation("curseur-invalide", "Le curseur de page est invalide.");
            }

            apres = curseur;
        }

        IReadOnlyCollection<Guid>? categories = null;
        if (filtre.Categorie is { } idCategorie)
        {
            var toutes = await depot.LireCategoriesAsync(annulation);
            if (toutes.All(c => c.IdCategorie != idCategorie))
            {
                return Erreur.Introuvable("categorie-introuvable", "Catégorie introuvable.");
            }

            categories = filtre.AvecSousCategories == false
                ? [idCategorie]
                : toutes.Where(c => c.IdCategorie == idCategorie || c.IdParent == idCategorie).Select(c => c.IdCategorie).ToList();
        }

        var paiements = await requetes.PaiementsAsync(
            new CriteresPaiements(filtre.Debut, filtre.Fin, categories, filtre.Comptes is { Count: > 0 } choisis ? choisis.Distinct().ToList() : null, filtre.Statut, apres, taille + 1),
            annulation);
        var page = paiements.Take(taille).Select(EnDto).ToList();
        var suivant = paiements.Count > taille ? Curseur(paiements[taille - 1]) : null;
        return new PagePaiementsDto(page, suivant);
    }

    // Un paiement.
    public async Task<Resultat<PaiementDto>> LireAsync(Guid idPaiement, CancellationToken annulation) =>
        await depot.LirePaiementAsync(idPaiement, annulation) is { } paiement ? EnDto(paiement) : Introuvable();

    // Change la catégorie d'un paiement ; avec « appliquer aux paiements similaires », crée ou remplace la
    // règle de son marchand et l'applique à tous ses paiements, sauf à ceux choisis un par un (RG-CLA-03).
    public async Task<Resultat<PaiementDto>> ChoisirCategorieAsync(Guid idPaiement, ChoixCategorieRequete requete, CancellationToken annulation)
    {
        var idCategorie = requete.IdCategorie!.Value;
        var paiement = await depot.LirePaiementAsync(idPaiement, annulation);
        if (paiement is null)
        {
            return Introuvable();
        }

        if (await depot.LireCategorieAsync(idCategorie, annulation) is null)
        {
            return Erreur.Introuvable("categorie-introuvable", "Catégorie introuvable.");
        }

        var maintenant = horloge.GetUtcNow();
        if (requete.AppliquerAuxSimilaires != true)
        {
            paiement.Choisir(idCategorie, maintenant);
            await unite.ValiderAsync(annulation);
            return EnDto(paiement);
        }

        if (paiement.CleMarchand is not { } cle || paiement.NomMarchand is not { } nom)
        {
            return Erreur.Conflit("marchand-inconnu", "Le marchand de ce paiement est inconnu : la règle ne peut pas être créée.");
        }

        await depot.VerrouillerClassementAsync(exclusif: true, annulation);
        await depot.DefinirRegleAsync(Identifiants.Nouveau(horloge), new Marchand(cle, nom), idCategorie, maintenant, annulation);
        paiement.AnnulerChoix(idCategorie, SourceCategorie.Regle, maintenant);
        await depot.AppliquerRegleAsync(cle, idCategorie, maintenant, annulation);
        await unite.ValiderAsync(annulation);
        return EnDto(paiement);
    }

    // Annule le choix fait sur un paiement : il reprend la catégorie de sa règle ou par défaut (RG-CLA-05).
    public async Task<Resultat<PaiementDto>> AnnulerChoixAsync(Guid idPaiement, CancellationToken annulation)
    {
        var paiement = await depot.LirePaiementAsync(idPaiement, annulation);
        if (paiement is null)
        {
            return Introuvable();
        }

        if (paiement.ChoixManuel)
        {
            await depot.VerrouillerClassementAsync(exclusif: false, annulation);
            var regle = paiement.CleMarchand is { } cle ? await depot.LireRegleParMarchandAsync(cle, annulation) : null;
            if (regle is not null)
            {
                paiement.AnnulerChoix(regle.IdCategorie, SourceCategorie.Regle, horloge.GetUtcNow());
            }
            else
            {
                var classeur = new Classeur(new Dictionary<string, Guid>(StringComparer.Ordinal), await depot.LireCategoriesSystemeAsync(annulation));
                paiement.AnnulerChoix(classeur.ParDefaut(paiement.CategorieFournisseur, paiement.CodeMcc), SourceCategorie.Defaut, horloge.GetUtcNow());
            }

            await unite.ValiderAsync(annulation);
        }

        return EnDto(paiement);
    }

    // Paiement en DTO.
    public static PaiementDto EnDto(Paiement p) => new(
        p.IdPaiement,
        p.IdCompte,
        p.DateOperation,
        p.Montant,
        p.Devise.Code,
        p.Libelle,
        p.NomMarchand,
        p.MontantOrigine,
        p.DeviseOrigine?.Code,
        p.Statut,
        p.IdCategorie,
        p.SourceCategorie,
        p.CleMarchand is not null);

    // Curseur opaque de la page suivante : date et identifiant du dernier paiement.
    private static string Curseur(Paiement dernier) =>
        CurseurPage.Ecrire(dernier.DateOperation.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), dernier.IdPaiement);

    // Curseur lu, ou null s'il est invalide.
    private static (DateOnly, Guid)? LireCurseur(string curseur) =>
        CurseurPage.Lire(curseur) is { } lu
        && DateOnly.TryParseExact(lu.Cle, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (date, lu.Id)
            : null;

    // Paiement introuvable.
    private static Erreur Introuvable() => Erreur.Introuvable("paiement-introuvable", "Paiement introuvable.");
}

// Règle affichée : le nom du marchand pour l'écran, la clé pour la relier aux paiements.
public sealed record RegleDto(Guid Id, string CleMarchand, string NomMarchand, Guid IdCategorie, DateTimeOffset CreeLe);

// Règles de classement (RG-CLA-06).
public sealed class GestionRegles(IDepotLedger depot, IUniteDeTravailLedger unite, TimeProvider horloge)
{
    // Règles de l'utilisateur.
    public async Task<IReadOnlyList<RegleDto>> ListerAsync(CancellationToken annulation) =>
        (await depot.LireReglesAsync(annulation))
            .OrderBy(r => r.NomMarchand, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.CleMarchand, StringComparer.Ordinal)
            .Select(r => new RegleDto(r.IdRegle, r.CleMarchand, r.NomMarchand, r.IdCategorie, r.CreeLe))
            .ToList();

    // Supprime une règle ; ses paiements reprennent leur catégorie par défaut, sauf ceux choisis un par un.
    public async Task<Resultat> SupprimerAsync(Guid idRegle, CancellationToken annulation)
    {
        var regle = await depot.LireRegleAsync(idRegle, annulation);
        if (regle is null)
        {
            return Erreur.Introuvable("regle-introuvable", "Règle introuvable.");
        }

        await depot.VerrouillerClassementAsync(exclusif: true, annulation);
        var classeur = new Classeur(new Dictionary<string, Guid>(StringComparer.Ordinal), await depot.LireCategoriesSystemeAsync(annulation));
        var maintenant = horloge.GetUtcNow();
        foreach (var paiement in await depot.LirePaiementsDeRegleAsync(regle.CleMarchand, annulation))
        {
            paiement.Reclasser(classeur.ParDefaut(paiement.CategorieFournisseur, paiement.CodeMcc), SourceCategorie.Defaut, maintenant);
        }

        depot.SupprimerRegle(regle);
        await unite.ValiderAsync(annulation);
        return Resultat.Succes();
    }
}
