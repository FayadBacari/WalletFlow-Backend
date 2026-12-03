using System.Text;

namespace WalletFlow.Domain.UsersAndSecurity;

// Un mot de passe tel qu'il part chez Keycloak (SS §2) : sous sa forme Unicode composée (NFC), comme le thème WalletFlow l'envoie
// depuis les pages de Keycloak. Keycloak compare les mots de passe tels qu'il les reçoit : un « é » tapé sous sa forme décomposée
// (« e » suivi de l'accent) donnerait sinon un autre mot de passe.
public static class PasswordText
{
    // Donne le mot de passe sous sa forme composée. Un texte mal formé, que .NET refuse de normaliser, reste tel quel : Keycloak le
    // refusera comme un mauvais mot de passe.
    public static string ToComposedForm(string password)
    {
        try
        {
            return password.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return password;
        }
    }
}
