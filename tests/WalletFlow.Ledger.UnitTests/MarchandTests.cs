using CsCheck;
using Shouldly;
using WalletFlow.Ledger.Domain;

namespace WalletFlow.Ledger.UnitTests;

// Marchand d'un paiement (RG-CLA-04, RG-ABO-02) : même clé d'un paiement à l'autre, identifiant du fournisseur
// d'abord, clé et nom dans les bornes du schéma, sans collision entre marchands distincts.
public sealed class MarchandTests
{
    private static readonly string[] LibellesFnac = ["CARTE X1234 FNAC PARIS", "CB X5678 Fnac Paris 02/11", "fnac paris", "FNAC-PARIS", "Fnâc Paris 14h02"];

    [Theory]
    [InlineData("CARTE X1234 CARREFOUR", "CARREFOUR")]
    [InlineData("CB CARREFOUR 04/11", "CARREFOUR")]
    [InlineData("PAIEMENT PAR CARTE 12.11.2026 14:32 Carrefour Market", "Carrefour Market")]
    [InlineData("PRLV SEPA FREE MOBILE", "FREE MOBILE")]
    [InlineData("VIR INST DE M. DUPONT REF 123456", "M. DUPONT REF")]
    [InlineData("**** **** **** 1234 AMAZON", "AMAZON")]
    [InlineData("NETFLIX.COM", "NETFLIX.COM")]
    [InlineData("Uber *Trip 9h45", "Uber Trip")]
    public void Le_nom_retire_ce_qui_change_d_un_paiement_a_l_autre(string libelle, string attendu) =>
        Marchand.NomDepuisLibelle(libelle).ShouldBe(attendu);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345678")]
    [InlineData("CARTE X1234 04/11")]
    [InlineData("A 1")]
    public void Sans_au_moins_deux_lettres_il_n_y_a_pas_de_marchand(string? libelle) =>
        Marchand.Determiner(null, libelle).ShouldBeNull();

    [Fact]
    public void Les_paiements_d_un_meme_marchand_ont_la_meme_cle()
    {
        var cles = LibellesFnac
            .Select(l => Marchand.Determiner(null, l)!.Cle)
            .Distinct()
            .ToList();
        cles.ShouldBe(["lib:FNAC PARIS"]);
    }

    [Fact]
    public void L_identifiant_du_fournisseur_passe_avant_le_libelle()
    {
        var marchand = Marchand.Determiner("  netflix ", "NETFLIX.COM AMSTERDAM")!;
        marchand.Cle.ShouldBe("id:netflix");
        marchand.Nom.ShouldBe("NETFLIX.COM AMSTERDAM");
        Marchand.Determiner("netflix", "1234")!.Nom.ShouldBe("netflix");
        Marchand.Determiner("net\u0000flix", "SPOTIFY")!.Cle.ShouldBe("lib:SPOTIFY");
    }

    [Fact]
    public void Deux_marchands_qui_ne_different_qu_au_dela_de_la_longueur_permise_ont_des_cles_differentes()
    {
        var debut = new string('a', 230);
        var premier = Marchand.Determiner(debut + "1", null)!;
        var second = Marchand.Determiner(debut + "2", null)!;
        premier.Cle.ShouldNotBe(second.Cle);
        premier.Cle.Length.ShouldBeLessThanOrEqualTo(Marchand.LongueurMax);
        premier.Cle.ShouldStartWith("id:sha256:");
        Marchand.Determiner(debut + "1", null)!.Cle.ShouldBe(premier.Cle);

        var libelle = new string('B', 199);
        var lib1 = Marchand.Determiner(null, libelle + "C")!;
        var lib2 = Marchand.Determiner(null, libelle + "D")!;
        lib1.Cle.ShouldNotBe(lib2.Cle);
        lib1.Cle.Length.ShouldBeLessThanOrEqualTo(Marchand.LongueurMax);
        Marchand.Determiner("netflix", null)!.Cle.ShouldBe("id:netflix");
    }

    [Fact]
    public void Deux_marchands_d_alphabets_non_latins_ont_des_cles_differentes()
    {
        var yandex = Marchand.Determiner(null, "CARTE X1234 ЯНДЕКС ТАКСИ")!;
        var ozon = Marchand.Determiner(null, "CARTE X1234 ОЗОН")!;
        yandex.Cle.ShouldNotBe(ozon.Cle);
        yandex.Cle.ShouldBe("lib:ЯНДЕКС ТАКСИ");
    }

    [Fact]
    public void Un_marchand_reste_dans_les_bornes_du_schema_quel_que_soit_le_libelle()
    {
        Gen.String.Sample(libelle =>
        {
            var marchand = Marchand.Determiner(null, libelle);
            if (marchand is null)
            {
                return;
            }

            marchand.Cle.Length.ShouldBeInRange(5, Marchand.LongueurMax);
            marchand.Nom.Length.ShouldBeInRange(2, Marchand.LongueurMax);
            marchand.Nom.Count(char.IsLetter).ShouldBeGreaterThanOrEqualTo(2);
            marchand.Nom.ShouldNotContain(c => char.IsControl(c));
            marchand.Cle.ShouldNotBe("lib:");
        });
    }

    [Fact]
    public void Ajouter_une_date_une_heure_ou_une_carte_ne_change_pas_la_cle()
    {
        var nom = Gen.Char['A', 'Z'].Array[3, 12].Select(c => new string(c));
        string[] ajouts = ["12/11", "02.11.2026", "14:32", "9h05", "X1234", "XXXX1234", "CB", "CARTE"];
        var bruit = Gen.Int[0, ajouts.Length - 1].Select(i => ajouts[i]);
        Gen.Select(nom, nom, bruit).Sample((a, b, ajout) =>
        {
            var libelle = a + " " + b;
            Marchand.Determiner(null, ajout + " " + libelle + " " + ajout)!.Cle.ShouldBe(Marchand.Determiner(null, libelle)!.Cle);
        });
    }

    [Fact]
    public void Un_nom_de_marchand_coupe_ne_separe_jamais_un_emoji()
    {
        var nom = Marchand.NomDepuisLibelle("CB " + new string('M', 198) + "\U0001F355 PIZZA").ShouldNotBeNull();
        nom.Length.ShouldBeLessThanOrEqualTo(200);
        nom.Any(char.IsSurrogate).ShouldBeFalse();
    }
}
