namespace WalletFlow.Domain.UsersAndSecurity;

// Le type d'un lien envoyé par e-mail (DD §4.1) : depuis Keycloak, seul le lien du support qui désactive la double
// authentification reste à l'API. Les autres liens (confirmation, récupération, déblocage, changement d'adresse) sont ceux de
// Keycloak.
public enum EmailTokenType
{
    TwoFactorDeactivation // desactivation_double_auth
}
