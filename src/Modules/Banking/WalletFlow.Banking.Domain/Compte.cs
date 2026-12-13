using System.Text.RegularExpressions;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Banking.Domain;

// Type d'un compte bancaire (RG-CNX-10).
public enum TypeCompte
{
    Courant,
    Epargne,
    Carte,
    Credit,
    Autre,
}

// Compte bancaire apporté par une connexion (RG-CNX-10, RG-CNX-11).
public sealed partial class Compte
{
    private Compte()
    {
    }

    public Guid IdCompte { get; private set; }

    public Guid IdConnexion { get; private set; }

    public IdUtilisateur IdUtilisateur { get; private set; }

    public string IdentifiantFournisseur { get; private set; } = string.Empty;

    public string Nom { get; private set; } = string.Empty;

    public TypeCompte Type { get; private set; }

    public Devise Devise { get; private set; }

    public bool Clos { get; private set; }

    // Identifiant du dernier paiement comptabilisé lu chez le fournisseur : la lecture suivante repart de là.
    public string? CurseurTransactions { get; private set; }

    // Plus petit identifiant des paiements en attente à la dernière lecture : s'il devient comptabilisé sous le
    // même identifiant, la lecture suivante doit repartir de lui, plus ancien que le curseur.
    public string? AttentePlusAncienne { get; private set; }

    // Identifiant à partir duquel relire les paiements comptabilisés : le plus petit du curseur et de l'attente
    // la plus ancienne.
    public string? DebutLecture =>
        AttentePlusAncienne is not null && ComparerIdentifiants(AttentePlusAncienne, CurseurTransactions) < 0 ? AttentePlusAncienne : CurseurTransactions;

    public DateTimeOffset CreeLe { get; private set; }

    // Nouveau compte d'une connexion, au nom masqué s'il ressemble à un numéro de compte (§5).
    public static Compte Creer(
        Guid id,
        Guid idConnexion,
        IdUtilisateur idUtilisateur,
        string identifiantFournisseur,
        string nomFourni,
        TypeCompte type,
        Devise devise,
        DateTimeOffset maintenant) => new()
        {
            IdCompte = id,
            IdConnexion = idConnexion,
            IdUtilisateur = idUtilisateur,
            IdentifiantFournisseur = identifiantFournisseur,
            Nom = Masquer(nomFourni),
            Type = type,
            Devise = devise,
            CreeLe = maintenant,
        };

    // Nom et type relus chez le fournisseur ; un compte de nouveau fourni n'est plus clos.
    public void MettreAJour(string nomFourni, TypeCompte type)
    {
        Nom = Masquer(nomFourni);
        Type = type;
        Clos = false;
    }

    // Compte que la banque ne fournit plus : conservé et marqué clos (RG-CNX-11).
    public void Clore() => Clos = true;

    // Avance le curseur de lecture, jamais en arrière (les identifiants du fournisseur sont croissants).
    public void AvancerCurseur(string? identifiant)
    {
        if (identifiant is not null && ComparerIdentifiants(identifiant, CurseurTransactions) > 0)
        {
            CurseurTransactions = identifiant;
        }
    }

    // Note la plus ancienne des attentes lues (null s'il n'y en a plus).
    public void NoterAttentes(IEnumerable<string> identifiants) =>
        AttentePlusAncienne = identifiants.Aggregate((string?)null, (min, id) => min is null || ComparerIdentifiants(id, min) < 0 ? id : min);

    // Compare deux identifiants numériques du fournisseur (longueur puis ordre), null étant le plus petit.
    public static int ComparerIdentifiants(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return (a is null ? 0 : 1) - (b is null ? 0 : 1);
        }

        var longueur = a.Length.CompareTo(b.Length);
        return longueur != 0 ? longueur : string.CompareOrdinal(a, b);
    }

    // Type du compte d'après la nature donnée par le fournisseur.
    public static TypeCompte TypeDepuisNature(string? nature) => nature switch
    {
        "account" or "checking" => TypeCompte.Courant,
        "savings" => TypeCompte.Epargne,
        "card" or "credit_card" or "debit_card" => TypeCompte.Carte,
        "credit" or "loan" or "mortgage" => TypeCompte.Credit,
        _ => TypeCompte.Autre,
    };

    // Nom affichable : un IBAN ou un numéro de compte n'en garde que ses 4 derniers caractères (§5),
    // caractères de contrôle et espaces superflus retirés, 200 caractères au plus.
    public static string Masquer(string? nomFourni)
    {
        var nom = Espaces().Replace(Textes.Enregistrable(nomFourni ?? string.Empty), " ").Trim();
        nom = Numero().Replace(nom, m =>
        {
            var compact = m.Value.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
            return "•••• " + compact[^4..];
        });
        if (nom.Length == 0)
        {
            return "Compte";
        }

        return Textes.Couper(nom, 200).TrimEnd();
    }

    // IBAN (2 lettres, 2 chiffres, puis 10 à 30 caractères, groupés ou non) ou suite d'au moins 8 chiffres.
    [GeneratedRegex(@"\b[A-Za-z]{2}\d{2}(?:[ ]?[A-Za-z0-9]){10,30}\b|\d(?:[ -]*\d){7,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Numero();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Espaces();
}
