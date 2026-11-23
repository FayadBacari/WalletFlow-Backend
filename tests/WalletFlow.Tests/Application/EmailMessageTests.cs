using WalletFlow.Application.Emails;

namespace WalletFlow.Tests.Application;

// Vérifie qu'un e-mail à envoyer, écrit dans un journal, ne donne ni son destinataire ni son texte, où se trouve souvent un lien à
// usage unique (SS §7).
public class EmailMessageTests
{
    [Fact]
    public void WrittenEmailGivesNeitherItsRecipientNorItsLink()
    {
        var message = new EmailMessage("visiteur@exemple.test", "Récupère ton compte", "https://walletflow.test/reset-password#token=jeton-secret");

        var written = message.ToString() ?? string.Empty;

        Assert.DoesNotContain("visiteur", written, StringComparison.Ordinal);
        Assert.DoesNotContain("jeton-secret", written, StringComparison.Ordinal);
    }
}
