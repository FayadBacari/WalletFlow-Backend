namespace WalletFlow.Domain.UsersAndSecurity;

// Règle du lien du support qui désactive la double authentification d'un compte Keycloak (GR Auth, SS §2) : 5 essais du mot de
// passe au plus (voir EmailToken.MaximumPasswordTries), et seulement si le mot de passe n'a pas changé depuis au moins 7 jours.
public static class TwoFactorAuthenticationRules
{
    public static readonly TimeSpan MinimumPasswordAgeForSupportLink = TimeSpan.FromDays(7);

    // Renvoie vrai si le mot de passe n'a pas changé depuis au moins 7 jours : le lien du support peut alors servir.
    // Sans changement connu, le mot de passe est celui de l'inscription, ou d'un changement de plus d'un an, effacé du journal.
    // Un voleur de la boîte mail qui vient de réinitialiser le mot de passe ne peut donc pas s'en servir (SS §2).
    public static bool IsPasswordOldEnoughForSupportLink(DateTime? lastPasswordChange, DateTime now)
    {
        return lastPasswordChange == null || lastPasswordChange <= now - MinimumPasswordAgeForSupportLink;
    }
}
