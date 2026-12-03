using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Support;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Administration;

// Un compte tel que l'administrateur le voit : son adresse, son état, et si sa double authentification est activée (SS §8).
// Rien d'autre : ni nom, ni banque, ni argent.
public record AdminAccountView(Guid Id, string Email, AccountState State, bool IsTwoFactorEnabled)
{
    // Crée la vue d'un compte : son blocage et sa double authentification viennent de Keycloak, le reste de la base.
    public static AdminAccountView Create(User account, KeycloakAccount keycloakState)
    {
        var state = AccountStateRules.FindState(account);
        if (state == AccountState.Active && keycloakState.IsLocked)
        {
            state = AccountState.Locked;
        }

        return new AdminAccountView(account.Id, account.Email, state, keycloakState.IsTwoFactorEnabled);
    }
}

// Un compte Keycloak qui ne s'est jamais connecté à l'application, tel que l'administrateur le voit : son identifiant chez
// Keycloak, son adresse, si elle est confirmée, et la date de l'inscription, en UTC.
public record AdminSignupView(Guid KeycloakId, string Email, bool IsEmailConfirmed, DateTime SignedUpAt)
{
    // Donne la vue de ce compte Keycloak, trouvé par cette adresse.
    public static AdminSignupView Create(KeycloakAccount account, string searchedEmail)
    {
        return new AdminSignupView(account.Subject, account.Email ?? searchedEmail, account.IsEmailConfirmed, account.CreatedAt);
    }
}

// Une demande de support dans la liste de l'administrateur : l'adresse où répondre est celle du compte, ou celle du visiteur.
// Le compte est vide pour un visiteur.
public record AdminSupportRequestItem(
    Guid Id,
    DateTime SentAt,
    SupportRequestStatus Status,
    string ReplyAddress,
    Guid? AccountId,
    int ResponseCount);

// Une demande de support avec son message et ses réponses, de la plus ancienne à la plus récente. Le message est du contenu
// non fiable : il est toujours affiché comme du texte (SS §8).
public record AdminSupportRequestDetails(
    Guid Id,
    DateTime SentAt,
    SupportRequestStatus Status,
    string ReplyAddress,
    Guid? AccountId,
    string Message,
    List<SupportResponseView> Responses);

// Les statistiques globales et anonymes (GR Admin) : les comptes par état, les blocages des 30 derniers jours, les connexions
// bancaires actives, et les demandes de support par état. Aucun chiffre ne porte sur l'argent. Un profil est actif ou en
// suppression ; un compte bloqué chez Keycloak reste compté actif, Keycloak ne donnant pas leur nombre. Les inscriptions non
// confirmées et les blocages viennent de Keycloak (et du journal pour les blocages d'avant) : le dépôt les laisse à 0, et
// AdminStatisticsService les remplit.
public record AdministrationStatistics(
    int ActiveAccounts,
    int AccountsBeingDeleted,
    int ActiveBankConnections,
    int SentRequests,
    int RequestsInProgress,
    int ResolvedRequests,
    int NotConfirmedAccounts = 0,
    int RecentLockouts = 0);
