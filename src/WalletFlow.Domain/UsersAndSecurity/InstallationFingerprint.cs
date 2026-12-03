using System.Security.Cryptography;
using System.Text;

namespace WalletFlow.Domain.UsersAndSecurity;

// L'empreinte d'une installation de l'application mobile pour un compte : elle remplace le jeton d'appareil d'un compte Keycloak
// (stratégie §5.8). L'application tire l'identifiant de son installation au hasard et le garde ; la base n'en garde que
// l'empreinte. Le compte entre dans l'empreinte : un téléphone partagé par deux comptes est un appareil pour chacun, et un
// identifiant copié d'un autre compte ne sert à rien.
public static class InstallationFingerprint
{
    // Donne l'empreinte SHA-256, en hexadécimal minuscule, de cette installation pour ce compte.
    public static string Of(Guid userId, Guid installationId)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("installation:" + userId.ToString("D") + ":" + installationId.ToString("D"))));
    }
}
