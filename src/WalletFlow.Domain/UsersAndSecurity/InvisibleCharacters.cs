using System.Globalization;
using System.Text;

namespace WalletFlow.Domain.UsersAndSecurity;

// Caractères qu'on ne voit pas à l'écran : caractères de contrôle (dont les retours à la ligne), de mise en forme,
// séparateurs de ligne, zones privées, caractères non attribués par Unicode, morceaux de caractère mal formés, et les quelques
// caractères qu'Unicode range parmi les lettres ou les symboles mais qui s'affichent comme un blanc (remplissages hangûl, case
// braille vide).
// Un texte qui en contient pourrait tromper un lecteur, compter un caractère qui ne se voit pas, ou ne plus se retaper (DD §3).
public static class InvisibleCharacters
{
    // Les lettres et symboles qui s'affichent comme un blanc : remplissages hangûl (U+115F, U+1160, U+3164, U+FFA0) et case
    // braille vide (U+2800). Un nom fait seulement d'eux paraîtrait vide.
    private static readonly HashSet<int> BlankLookingCharacters = new HashSet<int> { 0x115F, 0x1160, 0x3164, 0xFFA0, 0x2800 };

    // Renvoie vrai si le texte contient au moins un de ces caractères.
    public static bool AreIn(string text)
    {
        foreach (var character in text.EnumerateRunes())
        {
            if (IsInvisible(character))
            {
                return true;
            }
        }

        return false;
    }

    // Retire ces caractères d'un texte reçu d'ailleurs, par exemple d'une banque, au lieu de le refuser.
    // Un morceau de caractère mal formé disparaît aussi : le texte rendu est toujours bien formé.
    public static string Remove(string text)
    {
        var visibleText = new StringBuilder();

        foreach (var character in text.EnumerateRunes())
        {
            if (!IsInvisible(character))
            {
                visibleText.Append(character.ToString());
            }
        }

        return visibleText.ToString();
    }

    // Renvoie vrai si ce caractère ne se voit pas. Un morceau de caractère mal formé est lu par .NET
    // comme le caractère de remplacement U+FFFD : il compte lui aussi.
    public static bool IsInvisible(Rune character)
    {
        var category = Rune.GetUnicodeCategory(character);

        return character == Rune.ReplacementChar
            || BlankLookingCharacters.Contains(character.Value)
            || category == UnicodeCategory.Control
            || category == UnicodeCategory.Format
            || category == UnicodeCategory.LineSeparator
            || category == UnicodeCategory.ParagraphSeparator
            || category == UnicodeCategory.PrivateUse
            || category == UnicodeCategory.OtherNotAssigned;
    }
}
