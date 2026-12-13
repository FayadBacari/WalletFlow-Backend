using System.Text;

namespace WalletFlow.BuildingBlocks.Valeurs;

// Textes rendus enregistrables : PostgreSQL refuse le caractère nul et les moitiés de caractère orphelines
// (UTF-16 invalide), qu'une coupe au milieu d'un émoji produirait. Les commandes de sens d'écriture sont
// retirées : U+202E, par exemple, ferait lire « exe.erutcaf » comme « facture.exe » dans un e-mail.
public static class Textes
{
    // Remplace les caractères de contrôle par une espace ; retire les moitiés de caractère orphelines et les
    // commandes de sens d'écriture.
    public static string Enregistrable(string texte)
    {
        var sortie = new StringBuilder(texte.Length);
        var i = 0;
        while (i < texte.Length)
        {
            var c = texte[i];
            if (char.IsHighSurrogate(c) && i + 1 < texte.Length && char.IsLowSurrogate(texte[i + 1]))
            {
                sortie.Append(c).Append(texte[i + 1]);
                i += 2;
                continue;
            }

            if (!char.IsSurrogate(c) && !SensEcriture(c))
            {
                sortie.Append(char.IsControl(c) ? ' ' : c);
            }

            i++;
        }

        return sortie.ToString();
    }

    // Commandes invisibles qui changent le sens d'écriture (Unicode, annexe 9) : marques, plongements,
    // forçages et isolats.
    private static bool SensEcriture(char c) =>
        c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    // Coupe le texte à la longueur donnée sans séparer les deux moitiés d'un caractère (émoji, par exemple).
    public static string Couper(string texte, int longueur)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(longueur);
        if (texte.Length <= longueur)
        {
            return texte;
        }

        if (longueur == 0)
        {
            return string.Empty;
        }

        var fin = char.IsHighSurrogate(texte[longueur - 1]) ? longueur - 1 : longueur;
        return texte[..fin];
    }
}
