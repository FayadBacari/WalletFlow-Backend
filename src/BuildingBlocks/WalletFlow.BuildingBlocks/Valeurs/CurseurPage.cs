using System.Buffers.Text;
using System.Text;

namespace WalletFlow.BuildingBlocks.Valeurs;

// Curseur de pagination opaque pour le frontend : une clé de tri et un identifiant, « clé|identifiant » en
// base64url. Chaque liste choisit l'écriture de sa clé de tri (date du jour, instant en ticks UTC).
public static class CurseurPage
{
    // Longueur au-delà de laquelle un curseur est refusé sans être décodé.
    private const int LongueurMax = 100;

    // Curseur placé après l'élément de clé et d'identifiant donnés.
    public static string Ecrire(string cle, Guid id) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(cle + "|" + id.ToString("N")));

    // Clé et identifiant du curseur ; null s'il est absent, trop long ou mal formé.
    public static (string Cle, Guid Id)? Lire(string? curseur)
    {
        if (curseur is null || curseur.Length > LongueurMax)
        {
            return null;
        }

        try
        {
            var parties = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(curseur)).Split('|');
            return parties.Length == 2 && Guid.TryParseExact(parties[1], "N", out var id) ? (parties[0], id) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
