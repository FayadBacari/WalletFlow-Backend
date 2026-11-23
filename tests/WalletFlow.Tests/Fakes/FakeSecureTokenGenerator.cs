using System.Security.Cryptography;
using System.Text;
using WalletFlow.Application.Security;

namespace WalletFlow.Tests.Fakes;

// Remplace la création des jetons dans les tests : renvoie toujours le même jeton, facile à reconnaître. Ses empreintes sont de
// vraies empreintes SHA-256, comme celles du vrai générateur : le Domain refuse toute autre forme.
public class FakeSecureTokenGenerator : ISecureTokenGenerator
{
    public const string FixedToken = "faux-jeton-du-lien";

    // L'empreinte SHA-256 de FixedToken.
    public const string FixedHash = "d446db8934b1c1031a34fef28f38f1c007d888f3fac2f1b992d58440da01404e";

    // Renvoie toujours le même jeton et la même empreinte.
    public GeneratedSecureToken GenerateToken()
    {
        return new GeneratedSecureToken(FixedToken, FixedHash);
    }

    // Donne l'empreinte SHA-256 du jeton : FixedHash pour le faux jeton, une autre empreinte pour tout autre jeton.
    public string HashToken(string token)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    // Les tests de la double authentification utilisent le vrai générateur : chaque code de secours doit être différent.
    public string GenerateBackupCode()
    {
        throw new NotSupportedException("Ce faux générateur ne tire pas de code de secours.");
    }
}
