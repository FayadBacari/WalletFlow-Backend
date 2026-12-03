namespace WalletFlow.Domain.UsersAndSecurity;

// État d'un compte, tel que l'administrateur le voit (etat_compte, DD §11). Il n'est pas stocké : il se déduit
// de l'adresse confirmée, de la fin du blocage et de la demande de suppression.
public enum AccountState
{
    NotConfirmed,  // non_confirme
    Active,        // actif
    Locked,        // bloque
    BeingDeleted   // en_suppression
}

// Déduit l'état d'un profil (DD §11) d'après la base : une demande de suppression passe avant tout, le compte est alors
// inaccessible (GR Suppression). Le blocage se lit chez Keycloak (voir AdminAccountView). Un profil n'est jamais « non confirmé » :
// Keycloak confirme l'adresse avant sa création ; cet état ne sert qu'aux inscriptions Keycloak sans profil des statistiques.
public static class AccountStateRules
{
    // Donne l'état du profil.
    public static AccountState FindState(User account)
    {
        return account.DeletionRequestedAt != null ? AccountState.BeingDeleted : AccountState.Active;
    }
}
