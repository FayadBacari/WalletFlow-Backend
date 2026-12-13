using FluentValidation;
using WalletFlow.BuildingBlocks.Application;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;
using WalletFlow.Ledger.Application.Ports;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.Application.Cas;

// Catégorie affichée.
public sealed record CategorieDto(Guid Id, string Nom, string Couleur, Guid? IdParent, string? CodeSysteme, bool EstSysteme, bool HorsDepenses);

// Création ou modification d'une catégorie (RG-CAT-03 à RG-CAT-05).
public sealed record CategorieRequete(string? Nom, string? Couleur, Guid? IdParent);

// Nom de 1 à 40 caractères et couleur de la palette (RG-CAT-04).
public sealed class ValidationCategorie : AbstractValidator<CategorieRequete>
{
    // Règles de la requête.
    public ValidationCategorie()
    {
        RuleFor(r => r.Nom).Must(n => Categorie.NormaliserNom(n) is not null)
            .WithErrorCode("nom-invalide").WithMessage("Le nom fait de 1 à 40 caractères.");
        RuleFor(r => r.Couleur).Must(Palette.Contient)
            .WithErrorCode("couleur-invalide").WithMessage("La couleur doit être choisie dans la palette.");
    }
}

// Catégories de l'utilisateur (RG-CAT-01 à RG-CAT-08).
public sealed class GestionCategories(IDepotLedger depot, IUniteDeTravailLedger unite, IUtilisateurCourant utilisateur, TimeProvider horloge)
{
    // Catégories système puis catégories de l'utilisateur.
    public async Task<IReadOnlyList<CategorieDto>> ListerAsync(CancellationToken annulation)
    {
        var categories = await depot.LireCategoriesAsync(annulation);
        var horsDepenses = HorsDepenses(categories);
        return categories
            .OrderBy(c => c.EstSysteme ? 0 : 1)
            .ThenBy(c => c.Nom, StringComparer.OrdinalIgnoreCase)
            .Select(c => EnDto(c, horsDepenses))
            .ToList();
    }

    // Crée une catégorie de premier niveau ou une sous-catégorie.
    public async Task<Resultat<CategorieDto>> CreerAsync(CategorieRequete requete, CancellationToken annulation)
    {
        await depot.VerrouillerCategoriesAsync(annulation);
        var nom = Categorie.NormaliserNom(requete.Nom)!;
        var verification = await VerifierAsync(nom, requete.IdParent, null, annulation);
        if (verification is not null)
        {
            return verification;
        }

        var categorie = Categorie.Creer(Identifiants.Nouveau(horloge), utilisateur.Id, requete.IdParent, nom, requete.Couleur!, horloge.GetUtcNow());
        depot.AjouterCategorie(categorie);
        await unite.ValiderAsync(annulation);
        return EnDto(categorie, HorsDepenses(await depot.LireCategoriesAsync(annulation)));
    }

    // Renomme, recolore ou déplace une catégorie de l'utilisateur.
    public async Task<Resultat<CategorieDto>> ModifierAsync(Guid idCategorie, CategorieRequete requete, CancellationToken annulation)
    {
        await depot.VerrouillerCategoriesAsync(annulation);
        var categorie = await depot.LireCategorieAsync(idCategorie, annulation);
        if (categorie is null)
        {
            return Introuvable();
        }

        if (categorie.EstSysteme)
        {
            return CategorieSysteme();
        }

        var nom = Categorie.NormaliserNom(requete.Nom)!;
        var verification = await VerifierAsync(nom, requete.IdParent, categorie, annulation);
        if (verification is not null)
        {
            return verification;
        }

        categorie.Modifier(nom, requete.Couleur!, requete.IdParent);
        await unite.ValiderAsync(annulation);
        return EnDto(categorie, HorsDepenses(await depot.LireCategoriesAsync(annulation)));
    }

    // Supprime une catégorie ; ses paiements et ses règles passent dans la catégorie de remplacement (RG-CAT-07).
    public async Task<Resultat> SupprimerAsync(Guid idCategorie, Guid? idRemplacement, CancellationToken annulation)
    {
        await depot.VerrouillerCategoriesAsync(annulation);
        var categorie = await depot.LireCategorieAsync(idCategorie, annulation);
        if (categorie is null)
        {
            return Introuvable();
        }

        if (categorie.EstSysteme)
        {
            return CategorieSysteme();
        }

        if (await depot.ASousCategoriesAsync(idCategorie, annulation))
        {
            return Erreur.Conflit("categorie-avec-sous-categories", "Supprimez ou déplacez d'abord ses sous-catégories.");
        }

        if (idRemplacement is not { } remplacement || remplacement == idCategorie)
        {
            return Erreur.Validation("remplacement-requis", "Choisissez la catégorie qui reçoit ses paiements et ses règles.");
        }

        if (await depot.LireCategorieAsync(remplacement, annulation) is null)
        {
            return Erreur.Introuvable("remplacement-introuvable", "La catégorie de remplacement est introuvable.");
        }

        await depot.VerrouillerClassementAsync(exclusif: true, annulation);
        await depot.RemplacerCategorieAsync(idCategorie, remplacement, horloge.GetUtcNow(), annulation);
        depot.SupprimerCategorie(categorie);
        await unite.ValiderAsync(annulation);
        return Resultat.Succes();
    }

    // Vérifie le parent et le nom ; null si tout va bien.
    private async Task<Erreur?> VerifierAsync(string nom, Guid? idParent, Categorie? modifiee, CancellationToken annulation)
    {
        if (idParent is { } id)
        {
            if (id == modifiee?.IdCategorie)
            {
                return Erreur.Validation("parent-invalide", "Une catégorie ne peut pas être sa propre catégorie parente.");
            }

            var parent = await depot.LireCategorieAsync(id, annulation);
            if (parent is null)
            {
                return Erreur.Introuvable("parent-introuvable", "La catégorie parente est introuvable.");
            }

            if (parent.IdParent is not null)
            {
                return Erreur.Conflit("niveaux-categories", "Les catégories ont deux niveaux au plus.");
            }

            if (string.Equals(parent.CodeSysteme, CodesSysteme.AClasser, StringComparison.Ordinal))
            {
                return Erreur.Conflit("a-classer-sans-sous-categorie", "« À classer » ne peut pas avoir de sous-catégorie.");
            }

            if (modifiee is not null && await depot.ASousCategoriesAsync(modifiee.IdCategorie, annulation))
            {
                return Erreur.Conflit("categorie-avec-sous-categories", "Une catégorie qui a des sous-catégories reste au premier niveau.");
            }
        }
        else if (await depot.NomSystemeAsync(nom, annulation))
        {
            return Erreur.Conflit("nom-reserve", "Ce nom est celui d'une catégorie système.");
        }

        return await depot.NomPrisAsync(nom, idParent, modifiee?.IdCategorie, annulation)
            ? Erreur.Conflit("nom-deja-pris", "Une catégorie de même niveau porte déjà ce nom.")
            : null;
    }

    // Identifiants des catégories exclues du graphique, sous-catégories comprises (RG-CAT-08).
    internal static HashSet<Guid> HorsDepenses(IReadOnlyList<Categorie> categories)
    {
        var racines = categories.Where(c => CodesSysteme.HorsDepenses(c.CodeSysteme)).Select(c => c.IdCategorie).ToHashSet();
        return categories.Where(c => racines.Contains(c.IdCategorie) || (c.IdParent is { } p && racines.Contains(p))).Select(c => c.IdCategorie).ToHashSet();
    }

    // Catégorie en DTO.
    private static CategorieDto EnDto(Categorie c, HashSet<Guid> horsDepenses) =>
        new(c.IdCategorie, c.Nom, c.Couleur, c.IdParent, c.CodeSysteme, c.EstSysteme, horsDepenses.Contains(c.IdCategorie));

    // Catégorie introuvable.
    private static Erreur Introuvable() => Erreur.Introuvable("categorie-introuvable", "Catégorie introuvable.");

    // Catégorie système, non modifiable.
    private static Erreur CategorieSysteme() => Erreur.Conflit("categorie-systeme", "Les catégories système ne peuvent être ni modifiées ni supprimées.");
}
