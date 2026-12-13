using System.Numerics;
using System.Text.RegularExpressions;
using CsCheck;
using Shouldly;
using WalletFlow.Banking.Domain;

namespace WalletFlow.Banking.UnitTests;

// Comptes : nom masqué (§5), type, curseur de lecture, clôture (RG-CNX-10, RG-CNX-11).
public sealed partial class CompteTests
{
    [Theory]
    [InlineData("FR76 3000 6000 0112 3456 7890 189", "•••• 0189")]
    [InlineData("FR7630006000011234567890189", "•••• 0189")]
    [InlineData("Compte courant 12345678901", "Compte courant •••• 8901")]
    [InlineData("Livret A 1234-5678-9012", "Livret A •••• 9012")]
    [InlineData("GB29NWBK60161331926819", "•••• 6819")]
    [InlineData("Compte Joint", "Compte Joint")]
    [InlineData("Carte 1234", "Carte 1234")]
    [InlineData("  Revolut   EUR  ", "Revolut EUR")]
    [InlineData("", "Compte")]
    [InlineData(null, "Compte")]
    public void Le_nom_d_un_compte_ne_garde_que_les_quatre_derniers_caracteres_d_un_numero(string? fourni, string attendu) =>
        Compte.Masquer(fourni).ShouldBe(attendu);

    [Fact]
    public void Aucun_nom_masque_ne_contient_une_suite_de_huit_chiffres_ou_plus()
    {
        var caracteres = Gen.OneOf(Gen.Char['0', '9'], Gen.Char['A', 'Z'], Gen.Const(' '), Gen.Const('-'));
        caracteres.Array[0, 80].Select(c => new string(c)).Sample(nom =>
        {
            var masque = Compte.Masquer(nom);
            masque.Length.ShouldBeInRange(1, 200);
            HuitChiffres().IsMatch(masque.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal)).ShouldBeFalse(masque);
        });
    }

    [Fact]
    public void Un_nom_trop_long_est_coupe_a_200_caracteres() =>
        Compte.Masquer(new string('a', 500)).Length.ShouldBe(200);

    [Theory]
    [InlineData("checking", TypeCompte.Courant)]
    [InlineData("account", TypeCompte.Courant)]
    [InlineData("savings", TypeCompte.Epargne)]
    [InlineData("credit_card", TypeCompte.Carte)]
    [InlineData("debit_card", TypeCompte.Carte)]
    [InlineData("card", TypeCompte.Carte)]
    [InlineData("loan", TypeCompte.Credit)]
    [InlineData("mortgage", TypeCompte.Credit)]
    [InlineData("credit", TypeCompte.Credit)]
    [InlineData("crypto", TypeCompte.Autre)]
    [InlineData("ewallet", TypeCompte.Autre)]
    [InlineData(null, TypeCompte.Autre)]
    public void Le_type_suit_la_nature_du_fournisseur(string? nature, TypeCompte attendu) =>
        Compte.TypeDepuisNature(nature).ShouldBe(attendu);

    [Fact]
    public void La_comparaison_des_identifiants_suit_l_ordre_numerique()
    {
        Gen.Select(Gen.ULong, Gen.ULong).Sample((a, b) =>
            Math.Sign(Compte.ComparerIdentifiants(a.ToString(System.Globalization.CultureInfo.InvariantCulture), b.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                .ShouldBe(BigInteger.Compare(a, b)));
        Compte.ComparerIdentifiants(null, "1").ShouldBeLessThan(0);
        Compte.ComparerIdentifiants("1", null).ShouldBeGreaterThan(0);
        Compte.ComparerIdentifiants(null, null).ShouldBe(0);
    }

    [Fact]
    public void Le_curseur_n_avance_jamais_en_arriere()
    {
        var compte = Nouveau();
        compte.AvancerCurseur("1000");
        compte.AvancerCurseur("999");
        compte.AvancerCurseur(null);
        compte.CurseurTransactions.ShouldBe("1000");
        compte.AvancerCurseur("1001");
        compte.CurseurTransactions.ShouldBe("1001");
    }

    [Fact]
    public void La_lecture_repart_de_l_attente_la_plus_ancienne_si_elle_precede_le_curseur()
    {
        var compte = Nouveau();
        compte.NoterAttentes(["950"]);
        compte.DebutLecture.ShouldBeNull();
        compte.AvancerCurseur("1000");
        compte.NoterAttentes(["1005", "980", "9999"]);
        compte.AttentePlusAncienne.ShouldBe("980");
        compte.DebutLecture.ShouldBe("980");
        compte.NoterAttentes(["1005"]);
        compte.DebutLecture.ShouldBe("1000");
        compte.NoterAttentes([]);
        compte.AttentePlusAncienne.ShouldBeNull();
        compte.DebutLecture.ShouldBe("1000");
    }

    [Fact]
    public void Un_compte_de_nouveau_fourni_n_est_plus_clos()
    {
        var compte = Nouveau();
        compte.Clore();
        compte.Clos.ShouldBeTrue();
        compte.MettreAJour("Compte courant", TypeCompte.Courant);
        compte.Clos.ShouldBeFalse();
    }

    // Compte de test.
    private static Compte Nouveau() =>
        Compte.Creer(Guid.CreateVersion7(), Guid.CreateVersion7(), new(Guid.CreateVersion7()), "42", "Compte", TypeCompte.Courant, BuildingBlocks.Valeurs.Devise.Euro, DateTimeOffset.UtcNow);

    [GeneratedRegex(@"\d{8,}", RegexOptions.None, matchTimeoutMilliseconds: 100)]
    private static partial Regex HuitChiffres();

    [Fact]
    public void Un_nom_de_compte_garde_ses_emojis_entiers_et_perd_ses_caracteres_de_controle()
    {
        Compte.Masquer(new string('c', 199) + "\U0001F4B0" + "x").ShouldBe(new string('c', 199));
        Compte.Masquer("Pocket\0\u0007 voyage").ShouldBe("Pocket voyage");
        Compte.Masquer("\0\0").ShouldBe("Compte");
    }
}
