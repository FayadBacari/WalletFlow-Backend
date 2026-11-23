using System.Security.Cryptography;
using System.Text;

namespace WalletFlow.Domain.UsersAndSecurity;

// L'empreinte SHA-256 de l'empreinte d'un mot de passe : une connexion en attente de son code la garde à la place de l'empreinte
// elle-même, pour savoir si le mot de passe a changé pendant l'attente (SS §2), sans copier l'empreinte Argon2id ailleurs.
public static class PasswordHashFingerprint
{
    // Donne l'empreinte, en hexadécimal minuscule.
    public static string Of(string passwordHash)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)));
    }

    // Renvoie vrai si cette empreinte est celle de cette empreinte de mot de passe, en un temps qui ne dépend pas de leur contenu.
    public static bool Matches(string fingerprint, string passwordHash)
    {
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(fingerprint), Encoding.UTF8.GetBytes(Of(passwordHash)));
    }
}
