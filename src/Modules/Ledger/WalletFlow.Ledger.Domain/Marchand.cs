using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Ledger.Domain;

// Marchand d'un paiement (RG-CLA-04) : l'identifiant de marchand du fournisseur, à défaut le libellé débarrassé
// de ce qui change d'un paiement à l'autre (dates, heures, numéros de carte, références, mots de service).
public sealed partial record Marchand(string Cle, string Nom)
{
    // Longueur maximale de la clé et du nom (MPD).
    public const int LongueurMax = 200;

    // Mots qui décrivent le moyen de paiement, pas le marchand.
    private static readonly HashSet<string> MotsDeService = new(StringComparer.Ordinal)
    {
        "CARTE", "CB", "PAIEMENT", "PAIEMENTS", "PAR", "ACHAT", "ACHATS", "FACTURE", "PRLV", "PRELEVEMENT", "PRELEV",
        "SEPA", "VIR", "VIREMENT", "INST", "INSTANTANE", "RECU", "EMIS", "DE", "DU", "LE", "LA", "A", "AU", "EUR", "EUROS",
        "SDD", "TIP", "DEBIT", "CREDIT", "CONTACTLESS", "SANS", "CONTACT", "APPLE", "PAY", "GOOGLE", "WWW", "COM", "FR", "HTTPS",
    };

    // Marchand du paiement, ou null si aucun ne peut être déterminé.
    public static Marchand? Determiner(string? identifiantFournisseur, string? libelle)
    {
        var nom = NomDepuisLibelle(libelle);
        var identifiant = identifiantFournisseur?.Trim();
        if (!string.IsNullOrEmpty(identifiant) && !identifiant.Any(char.IsControl))
        {
            return new Marchand(CleBornee("id:", identifiant), nom ?? Couper(identifiant));
        }

        return nom is null ? null : new Marchand(CleBornee("lib:", Comparable(nom)), nom);
    }

    // Libellé nettoyé, en conservant sa casse ; null s'il ne reste pas au moins deux lettres.
    public static string? NomDepuisLibelle(string? libelle)
    {
        if (string.IsNullOrWhiteSpace(libelle))
        {
            return null;
        }

        var texte = Variable().Replace(libelle.Normalize(NormalizationForm.FormC), " ");
        var mots = Separateurs().Split(texte)
            .Where(m => m.Length > 0 && !MotsDeService.Contains(SansAccents(m).ToUpperInvariant()) && m.Count(char.IsAsciiDigit) < 3)
            .ToList();
        var nom = string.Join(' ', mots).Trim(' ', '-', '.', ',', '/', '\'');
        return nom.Count(char.IsLetter) >= 2 ? Couper(nom) : null;
    }

    // Clé comparable : majuscules, sans accents, lettres (de tout alphabet) et chiffres seulement.
    private static string Comparable(string nom)
    {
        var texte = SansAccents(nom).ToUpperInvariant();
        var cle = new StringBuilder(texte.Length);
        foreach (var c in texte)
        {
            cle.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        return Espaces().Replace(cle.ToString(), " ").Trim();
    }

    // Texte sans accents.
    private static string SansAccents(string texte)
    {
        var decompose = texte.Normalize(NormalizationForm.FormD);
        var resultat = new StringBuilder(decompose.Length);
        foreach (var c in decompose.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        {
            resultat.Append(c);
        }

        return resultat.ToString().Normalize(NormalizationForm.FormC);
    }

    // Clé du marchand ; une valeur trop longue pour la colonne est remplacée par son empreinte SHA-256 au lieu
    // d'être coupée : deux marchands qui ne diffèrent qu'après la coupe auraient partagé la même clé.
    private static string CleBornee(string prefixe, string valeur)
    {
        var cle = prefixe + valeur;
        return cle.Length <= LongueurMax
            ? cle
            : prefixe + "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(valeur)));
    }

    // Texte coupé à la longueur permise.
    private static string Couper(string texte) => Textes.Couper(texte, LongueurMax).TrimEnd();

    // Dates, heures, numéros de carte masqués et caractères de contrôle.
    [GeneratedRegex(@"\b\d{1,2}[/.\-]\d{1,2}(?:[/.\-]\d{2,4})?\b|\b\d{1,2}[:hH]\d{2}\b|[Xx*]{2,}\d{2,4}|\b[Xx]\d{4}\b|\p{C}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Variable();

    // Espaces et ponctuation qui séparent les mots.
    [GeneratedRegex(@"[\s*#:;|_,()\[\]{}""]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Separateurs();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Espaces();
}
