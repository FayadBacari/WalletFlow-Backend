namespace WalletFlow.Application.Configuration;

// Adresse publique du site de WalletFlow, qui sert à construire les liens envoyés par e-mail.
// Ces liens pointent uniquement vers le domaine de WalletFlow, en HTTPS (SS §9).
public class PublicWebsiteSettings
{
    // La page du site où écrire au support.
    public const string SupportPagePath = "/support";

    public string PublicWebsiteAddress { get; }

    // Refuse une adresse absente, qui n'est pas une adresse absolue en HTTPS, ou qui porte autre chose qu'un nom de site et son
    // port : un chemin, une requête, un fragment ou un nom d'utilisateur fausseraient chaque lien construit ici.
    public PublicWebsiteSettings(string? websiteAddress)
    {
        if (string.IsNullOrWhiteSpace(websiteAddress))
        {
            throw new InvalidOperationException("Le réglage « PublicWebsiteAddress » est absent.");
        }

        if (!Uri.TryCreate(websiteAddress, UriKind.Absolute, out var address)
            || address.Scheme != Uri.UriSchemeHttps
            || address.Host.Length == 0
            || address.UserInfo.Length != 0
            || address.AbsolutePath != "/"
            || address.Query.Length != 0
            || address.Fragment.Length != 0
            || websiteAddress.Trim() != websiteAddress)
        {
            throw new InvalidOperationException(
                "Le réglage « PublicWebsiteAddress » doit être l'adresse du site en HTTPS, sans chemin, comme https://walletflow.fr.");
        }

        PublicWebsiteAddress = address.GetLeftPart(UriPartial.Authority);
    }

    // Donne l'adresse fixe d'une page du site, par exemple celle où la banque renvoie l'utilisateur (SS §7).
    public string BuildPageAddress(string pagePath)
    {
        return PublicWebsiteAddress + pagePath;
    }

    // Donne l'adresse de la page où écrire au support : les e-mails de sécurité et du support y renvoient (SS §9).
    public string BuildSupportPageAddress()
    {
        return BuildPageAddress(SupportPagePath);
    }

    // Construit un lien vers une page du site, qui demande une action avant de l'accomplir (SS §2).
    // Le jeton est placé après le # : il n'est jamais envoyé au serveur quand la page s'ouvre,
    // et n'apparaît donc pas dans ses journaux (SS §7).
    public string BuildLink(string pagePath, string token)
    {
        return PublicWebsiteAddress + pagePath + "#token=" + token;
    }
}
