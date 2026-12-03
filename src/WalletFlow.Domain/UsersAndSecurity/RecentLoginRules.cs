namespace WalletFlow.Domain.UsersAndSecurity;

// Une action sensible faite avec un jeton de Keycloak, comme télécharger ses données ou supprimer son compte, demande une
// connexion récente : l'utilisateur vient de confirmer son identité chez Keycloak (GR Compte, GR Suppression).
public static class RecentLoginRules
{
    // Âge le plus grand de la connexion : 5 minutes, la durée d'un jeton d'accès de Keycloak.
    public static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(5);

    // Renvoie vrai si une connexion de ce moment est assez récente à cet instant. Une date à venir, que le jeton n'accepte qu'à
    // 30 secondes près, compte comme récente.
    public static bool IsRecent(DateTime loggedInAt, DateTime now)
    {
        return now - loggedInAt <= MaximumAge;
    }
}
