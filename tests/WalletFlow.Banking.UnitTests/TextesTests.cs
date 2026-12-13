using Shouldly;
using WalletFlow.Banking.Domain;
using WalletFlow.BuildingBlocks.Resultats;
using WalletFlow.BuildingBlocks.Valeurs;

namespace WalletFlow.Banking.UnitTests;

// Textes venus de la banque, nettoyés avant d'être enregistrés puis affichés dans l'application et les
// e-mails ; détails d'erreur renvoyés au frontend.
public sealed class TextesTests
{
    [Theory]
    [InlineData("Facture\u202Eexe.pdf", "Factureexe.pdf")]
    [InlineData("\u2067Netflix\u2069", "Netflix")]
    [InlineData("A\u200EB\u200FC\u061CD", "ABCD")]
    [InlineData("\u202ACompte\u202B \u202Cjoint\u202D", "Compte joint")]
    [InlineData("Café \uD83C\uDF55\u200D", "Café \uD83C\uDF55\u200D")]
    [InlineData("Ligne\nsuivante\u0000", "Ligne suivante ")]
    public void Les_commandes_de_sens_d_ecriture_sont_retirees(string fourni, string attendu) =>
        Textes.Enregistrable(fourni).ShouldBe(attendu);

    [Theory]
    [InlineData("\u202ERevolut EUR", "Revolut EUR")]
    [InlineData("FR76 3000 6000 0112 3456\u2066 7890 189", "•••• 0189")]
    public void Le_nom_d_un_compte_ne_garde_pas_de_commande_de_sens_d_ecriture(string fourni, string attendu) =>
        Compte.Masquer(fourni).ShouldBe(attendu);

    [Theory]
    [InlineData("code")]
    [InlineData("Type")]
    [InlineData("title")]
    [InlineData("status")]
    [InlineData("detail")]
    [InlineData("instance")]
    public void Un_detail_ne_peut_pas_remplacer_un_champ_de_la_reponse(string cle) =>
        Should.Throw<ArgumentException>(() => Erreur.Conflit("essai", "Essai.").AvecDetail(cle, "x"));

    [Fact]
    public void Un_detail_libre_est_garde() =>
        Erreur.Conflit("essai", "Essai.").AvecDetail("reessayerApres", "2026-12-13").Details["reessayerApres"].ShouldBe("2026-12-13");
}
