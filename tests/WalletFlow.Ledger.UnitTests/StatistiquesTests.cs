using Shouldly;
using WalletFlow.Ledger.Application.Cas;

namespace WalletFlow.Ledger.UnitTests;

// Total dépensé d'une catégorie (RG-STA-03) : les débits moins les crédits, sauf pour « À classer » où seuls
// les débits comptent.
public sealed class StatistiquesTests
{
    [Theory]
    [InlineData(100, 30, false, 70)]
    [InlineData(100, 130, false, -30)]
    [InlineData(100, 30, true, 100)]
    public void Le_total_d_une_categorie_compte_les_credits_sauf_pour_a_classer(int debits, int credits, bool aClasser, int attendu) =>
        Statistiques.Total(debits, credits, aClasser).ShouldBe(attendu);
}
