using WalletFlow.Infrastructure.Emails;

namespace WalletFlow.Tests.Infrastructure;

// Vérifie le texte en français de l'e-mail du lien du support qui désactive la double authentification.
public class FrenchTwoFactorLinkEmailsTests
{
    private const string Recipient = "visiteur@exemple.test";
    private const string Link = "https://walletflow.test/page#token=jeton-du-test";

    // Le lien du support dit tout ce qu'il demande et quand il ne marche pas : le mot de passe, 24 heures, 7 jours sans
    // changement, 5 essais, et la fermeture des sessions. Il finit par la page de support, seule sur sa ligne (SS §2, §9).
    [Fact]
    public void SupportLinkEmailSaysWhatTheLinkNeeds()
    {
        var email = new FrenchTwoFactorLinkEmails().CreateTwoFactorDeactivationLinkEmail(Recipient, Link, "https://walletflow.test/support");

        Assert.Equal(Recipient, email.RecipientAddress);
        Assert.Equal("Désactive la double authentification de ton compte WalletFlow", email.Subject);
        Assert.Contains("puis saisis ton mot de passe :\n" + Link + "\n", email.Body);
        Assert.Contains("Ce lien est valable 24 heures et ne sert qu'une seule fois.", email.Body);
        Assert.Contains("Il ne marche pas si ton mot de passe a changé il y a moins de 7 jours, et 5 mauvais mots de passe l'annulent.", email.Body);
        Assert.Contains("ferme toutes les sessions de ton compte", email.Body);
        Assert.EndsWith("Écris aussi au support de WalletFlow :\nhttps://walletflow.test/support", email.Body);
    }
}
