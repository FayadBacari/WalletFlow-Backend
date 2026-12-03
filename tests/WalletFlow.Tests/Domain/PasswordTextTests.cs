using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Tests.Domain;

// Vérifie la forme des mots de passe que l'API envoie à Keycloak (SS §2) : composée (NFC), comme celle que le thème WalletFlow
// envoie depuis les pages de Keycloak.
public class PasswordTextTests
{
    // Un accent décomposé devient composé ; un mot de passe déjà composé ne change pas, ni une ligature, que NFC garde.
    [Theory]
    [InlineData("Café-Mot-De-Passe-9", "Café-Mot-De-Passe-9")]
    [InlineData("Café-Mot-De-Passe-9", "Café-Mot-De-Passe-9")]
    [InlineData("Crème-Brûlée-9", "Crème-Brûlée-9")]
    [InlineData("ﬁchier-Mot-De-Passe-9", "ﬁchier-Mot-De-Passe-9")]
    public void PasswordIsSentComposed(string typed, string sent)
    {
        Assert.Equal(sent, PasswordText.ToComposedForm(typed));
    }

    // Un texte mal formé (une moitié de caractère seule) reste tel quel, sans erreur : Keycloak le refusera.
    [Fact]
    public void MalformedPasswordStaysAsTyped()
    {
        var typed = "Mot-De-Passe-\uD800-9";

        Assert.Equal(typed, PasswordText.ToComposedForm(typed));
    }
}
