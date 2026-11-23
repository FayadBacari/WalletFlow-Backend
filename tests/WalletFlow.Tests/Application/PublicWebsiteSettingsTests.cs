using WalletFlow.Application.Configuration;

namespace WalletFlow.Tests.Application;

// Vérifie le réglage de l'adresse du site : les liens envoyés par e-mail restent en HTTPS (SS §9).
public class PublicWebsiteSettingsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingWebsiteAddressIsRefusedAtStartup(string? missingAddress)
    {
        Assert.Throws<InvalidOperationException>(() => new PublicWebsiteSettings(missingAddress));
    }

    [Theory]
    [InlineData("http://walletflow.test")]
    [InlineData("walletflow.test")]
    public void WebsiteAddressWithoutHttpsIsRefusedAtStartup(string httpAddress)
    {
        Assert.Throws<InvalidOperationException>(() => new PublicWebsiteSettings(httpAddress));
    }

    // Seuls le nom du site et son port : tout autre morceau fausserait chaque lien construit à partir de l'adresse.
    [Theory]
    [InlineData("https://")]
    [InlineData("https:///chemin")]
    [InlineData("https://walletflow.test/app")]
    [InlineData("https://walletflow.test/?page=1")]
    [InlineData("https://walletflow.test/#ancre")]
    [InlineData("https://nom@walletflow.test")]
    [InlineData("https://walletflow.test ")]
    [InlineData("HTTPS:walletflow.test")]
    public void WebsiteAddressWithAnythingButASiteNameIsRefusedAtStartup(string address)
    {
        Assert.Throws<InvalidOperationException>(() => new PublicWebsiteSettings(address));
    }

    // Un port est permis, et la casse du nom n'empêche pas l'adresse de servir.
    [Theory]
    [InlineData("https://walletflow.test:8443", "https://walletflow.test:8443")]
    [InlineData("https://WalletFlow.test", "https://walletflow.test")]
    public void WebsiteAddressKeepsItsPortAndItsNameInLowerCase(string address, string expected)
    {
        Assert.Equal(expected, new PublicWebsiteSettings(address).PublicWebsiteAddress);
    }

    // Le jeton est après le # : il n'est jamais envoyé au serveur quand la page s'ouvre (SS §7).
    [Fact]
    public void LinkContainsThePageAndTheTokenAfterTheHashSign()
    {
        var settings = new PublicWebsiteSettings("https://walletflow.test/");

        var link = settings.BuildLink("/reset-password", "jeton-du-lien");

        Assert.Equal("https://walletflow.test/reset-password#token=jeton-du-lien", link);
    }

    [Fact]
    public void FinalSlashOfTheWebsiteAddressIsRemoved()
    {
        var settings = new PublicWebsiteSettings("https://walletflow.test/");

        Assert.Equal("https://walletflow.test", settings.PublicWebsiteAddress);
    }
}
