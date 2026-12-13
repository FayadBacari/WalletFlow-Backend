using Shouldly;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.UnitTests;

// Catégorie d'un paiement (RG-CLA-01) : règle du marchand, puis catégorie de la banque, puis code MCC, et
// « À classer » en dernier ; nom d'une catégorie normalisé et borné (RG-CAT-04).
public sealed class ClassementTests
{
    private static readonly Dictionary<string, Guid> Systeme = typeof(CodesSysteme)
        .GetFields()
        .Where(f => f.IsLiteral)
        .ToDictionary(f => (string)f.GetRawConstantValue()!, _ => Guid.CreateVersion7(), StringComparer.Ordinal);

    [Theory]
    [InlineData("food_and_groceries", null, CodesSysteme.Courses)]
    [InlineData(" Food_And_Groceries ", null, CodesSysteme.Courses)]
    [InlineData("salary", "5411", CodesSysteme.Revenus)]
    [InlineData(null, "5411", CodesSysteme.Courses)]
    [InlineData("inconnue", "4899", CodesSysteme.Abonnements)]
    [InlineData(null, "3000", CodesSysteme.Voyages)]
    [InlineData(null, "3350", CodesSysteme.Voyages)]
    [InlineData(null, "3351", CodesSysteme.Transports)]
    [InlineData(null, "3999", CodesSysteme.Voyages)]
    [InlineData(null, "5999", CodesSysteme.Shopping)]
    [InlineData(null, "0742", null)]
    [InlineData(null, "54x1", null)]
    [InlineData(null, "541", null)]
    [InlineData(null, null, null)]
    public void La_correspondance_par_defaut_suit_la_banque_puis_le_mcc(string? categorie, string? mcc, string? attendu) =>
        CorrespondanceDefaut.Pour(categorie, mcc).ShouldBe(attendu);

    [Fact]
    public void Toutes_les_correspondances_menent_a_une_categorie_systeme_de_depense_ou_de_revenu()
    {
        var codes = Enumerable.Range(0, 10000).Select(m => CorrespondanceDefaut.Pour(null, m.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)))
            .OfType<string>()
            .Distinct()
            .ToList();
        codes.ShouldAllBe(c => Systeme.ContainsKey(c));
        codes.ShouldNotContain(CodesSysteme.VirementsInternes);
        codes.ShouldNotContain(CodesSysteme.AClasser);
    }

    [Fact]
    public void La_regle_du_marchand_passe_avant_le_defaut_et_a_classer_ferme_la_marche()
    {
        var culture = Guid.CreateVersion7();
        var classeur = new Classeur(new Dictionary<string, Guid>(StringComparer.Ordinal) { ["lib:FNAC"] = culture }, Systeme);
        classeur.Classer("lib:FNAC", "food_and_groceries", null).ShouldBe((culture, SourceCategorie.Regle));
        classeur.Classer("lib:fnac", "food_and_groceries", null).ShouldBe((Systeme[CodesSysteme.Courses], SourceCategorie.Defaut));
        classeur.Classer(null, null, null).ShouldBe((Systeme[CodesSysteme.AClasser], SourceCategorie.Defaut));
    }

    [Theory]
    [InlineData("  Culture   et  loisirs ", "Culture et loisirs")]
    [InlineData("Café", "Café")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("Ligne\nsuivante", null)]
    [InlineData("1234567890123456789012345678901234567890", "1234567890123456789012345678901234567890")]
    [InlineData("12345678901234567890123456789012345678901", null)]
    public void Le_nom_d_une_categorie_est_normalise_et_borne(string nom, string? attendu) =>
        Categorie.NormaliserNom(nom).ShouldBe(attendu);
}
