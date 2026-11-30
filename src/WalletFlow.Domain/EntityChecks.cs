namespace WalletFlow.Domain;

// Les contrôles que les constructeurs des entités font sur ce qu'ils reçoivent : une entité créée par le code de l'application
// est toujours valable. Chaque refus lève une ArgumentException qui nomme le paramètre, sans jamais recopier sa valeur.
public static class EntityChecks
{
    // Longueur d'une empreinte SHA-256 écrite en hexadécimal, comme les colonnes CHAR(64) du MPD.
    public const int TokenHashLength = 64;

    // Renvoie l'identifiant s'il n'est pas vide.
    public static Guid RequireId(Guid id, string parameterName)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("L'identifiant est vide.", parameterName);
        }

        return id;
    }

    // Renvoie l'identifiant s'il est absent ou s'il n'est pas vide.
    public static Guid? RequireOptionalId(Guid? id, string parameterName)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("L'identifiant est vide.", parameterName);
        }

        return id;
    }

    // Renvoie le texte s'il a au moins un caractère et au plus ce nombre.
    public static string RequireText(string? text, int maximumLength, string parameterName)
    {
        if (string.IsNullOrEmpty(text) || text.Length > maximumLength)
        {
            throw new ArgumentException("Le texte est vide ou trop long.", parameterName);
        }

        return text;
    }

    // Renvoie l'empreinte si elle a la forme d'une empreinte SHA-256 en hexadécimal minuscule.
    public static string RequireTokenHash(string? hash, string parameterName)
    {
        if (hash == null || hash.Length != TokenHashLength || !hash.All(character => char.IsAsciiHexDigitLower(character) || char.IsAsciiDigit(character)))
        {
            throw new ArgumentException("L'empreinte n'a pas la forme d'une empreinte SHA-256.", parameterName);
        }

        return hash;
    }

    // Renvoie la valeur si elle fait partie de son énumération.
    public static TEnum RequireDefined<TEnum>(TEnum value, string parameterName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(parameterName, "Cette valeur n'est pas dans la liste.");
        }

        return value;
    }
}
