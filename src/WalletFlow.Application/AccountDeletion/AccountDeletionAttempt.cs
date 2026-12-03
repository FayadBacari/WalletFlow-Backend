using System.Net;

namespace WalletFlow.Application.AccountDeletion;

// Ce que la demande de suppression reçoit de la route.
public class AccountDeletionAttempt
{
    // L'identifiant vient du jeton, jamais de la requête (SS §4).
    public required Guid UserId { get; init; }

    // Le moment de la dernière connexion à Keycloak (auth_time du jeton) : elle doit dater de moins de 5 minutes.
    public required DateTime KeycloakLoginAt { get; init; }

    public IPAddress? IpAddress { get; init; }
}
