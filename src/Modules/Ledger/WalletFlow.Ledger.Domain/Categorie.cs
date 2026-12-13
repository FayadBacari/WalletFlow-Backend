using System.Text.RegularExpressions;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Ledger.Domain;

// Codes des catégories système (RG-CAT-01), tels qu'enregistrés par le MPD.
public static class CodesSysteme
{
    public const string Loyer = "loyer";
    public const string Courses = "courses";
    public const string RestaurantsSorties = "restaurants_sorties";
    public const string Transports = "transports";
    public const string Sante = "sante";
    public const string Shopping = "shopping";
    public const string Loisirs = "loisirs";
    public const string Abonnements = "abonnements";
    public const string Factures = "factures";
    public const string Assurances = "assurances";
    public const string ImpotsTaxes = "impots_taxes";
    public const string Epargne = "epargne";
    public const string Voyages = "voyages";
    public const string FraisBancaires = "frais_bancaires";
    public const string RetraitsEspeces = "retraits_especes";
    public const string AutresDepenses = "autres_depenses";
    public const string Revenus = "revenus";
    public const string VirementsInternes = "virements_internes";
    public const string AClasser = "a_classer";

    // Catégories exclues du graphique des dépenses, avec leurs sous-catégories (RG-CAT-08).
    public static bool HorsDepenses(string? code) => code is Revenus or VirementsInternes;
}

// Couleurs offertes aux catégories de l'utilisateur (RG-CAT-04).
public static class Palette
{
    public static IReadOnlyList<string> Couleurs { get; } =
    [
        "#E53935", "#D81B60", "#8E24AA", "#5E35B1", "#3949AB", "#1E88E5", "#039BE5", "#00ACC1",
        "#00897B", "#43A047", "#7CB342", "#C0CA33", "#FDD835", "#FFB300", "#FB8C00", "#F4511E",
        "#6D4C41", "#757575", "#546E7A", "#263238",
    ];

    // Vrai si la couleur fait partie de la palette (lettres majuscules, comme le MPD).
    public static bool Contient(string? couleur) => couleur is not null && Couleurs.Contains(couleur, StringComparer.Ordinal);
}

// Catégorie système ou de l'utilisateur, sur deux niveaux au plus (RG-CAT-01 à RG-CAT-07).
public sealed partial class Categorie
{
    // Longueur maximale d'un nom (RG-CAT-04).
    public const int LongueurNomMax = 40;

    // Nombre maximal de catégories d'un utilisateur (RG-CAT-06).
    public const int NombreMax = 100;

    private Categorie()
    {
    }

    public Guid IdCategorie { get; private set; }

    public IdUtilisateur? IdUtilisateur { get; private set; }

    public Guid? IdParent { get; private set; }

    public string? CodeSysteme { get; }

    public string Nom { get; private set; } = string.Empty;

    public string Couleur { get; private set; } = string.Empty;

    public DateTimeOffset CreeLe { get; private set; }

    public bool EstSysteme => CodeSysteme is not null;

    // Catégorie de l'utilisateur ; nom normalisé et couleur de la palette vérifiés par l'appelant.
    public static Categorie Creer(Guid id, IdUtilisateur utilisateur, Guid? parent, string nom, string couleur, DateTimeOffset maintenant) => new()
    {
        IdCategorie = id,
        IdUtilisateur = utilisateur,
        IdParent = parent,
        Nom = nom,
        Couleur = couleur,
        CreeLe = maintenant,
    };

    // Renomme, recolore et déplace la catégorie (RG-CAT-05). Les catégories système ne se modifient pas.
    public void Modifier(string nom, string couleur, Guid? parent)
    {
        if (EstSysteme)
        {
            throw new InvalidOperationException("Les catégories système ne se modifient pas.");
        }

        Nom = nom;
        Couleur = couleur;
        IdParent = parent;
    }

    // Nom débarrassé des espaces superflus ; null s'il est vide, trop long ou contient un caractère de contrôle.
    public static string? NormaliserNom(string? nom)
    {
        if (nom is null || nom.Any(char.IsControl))
        {
            return null;
        }

        var propre = Espaces().Replace(nom.Normalize(System.Text.NormalizationForm.FormC), " ").Trim();
        return propre.Length is >= 1 and <= LongueurNomMax ? propre : null;
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Espaces();
}

// Règle de classement : tous les paiements d'un marchand vont dans une catégorie (RG-CLA-03, RG-CLA-06, RG-CLA-07).
// Elle est écrite en une instruction SQL qui résiste aux demandes simultanées (DefinirRegleAsync) : ici, elle n'est
// que lue.
public sealed class RegleClassement
{
    // Nombre maximal de règles d'un utilisateur (RG-CLA-07).
    public const int NombreMax = 500;

    public Guid IdRegle { get; init; }

    public IdUtilisateur IdUtilisateur { get; init; }

    public Guid IdCategorie { get; init; }

    public string CleMarchand { get; init; } = string.Empty;

    // Nom lisible du marchand, affiché dans la liste des règles (RG-CLA-06).
    public string NomMarchand { get; init; } = string.Empty;

    public DateTimeOffset CreeLe { get; init; }
}
