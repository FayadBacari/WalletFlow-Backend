using System.Net;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.AccountDeletion;

// Ce qui suit une demande de suppression enregistrée (GR Suppression) : l'autorisation de chaque banque est révoquée chez le
// prestataire, puis, pour un compte Keycloak, toutes ses sessions sont fermées chez Keycloak. Aucune de ces suites ne bloque la
// demande : une révocation ratée est réessayée par la tâche de fond, et un jeton d'avant la demande est refusé de toute façon
// (voir KeycloakTokenAccessService) ; la fermeture des sessions rend seulement les jetons de rafraîchissement inutiles plus tôt.
public class AccountDeletionFollowUp
{
    private readonly DeletedAccountBankRevocation bankRevocation;
    private readonly IKeycloakAccounts keycloakAccounts;

    // Reçoit la révocation des banques et les comptes de Keycloak.
    public AccountDeletionFollowUp(DeletedAccountBankRevocation bankRevocation, IKeycloakAccounts keycloakAccounts)
    {
        this.bankRevocation = bankRevocation;
        this.keycloakAccounts = keycloakAccounts;
    }

    // Révoque les banques du compte, puis ferme ses sessions chez Keycloak. Renvoie faux si Keycloak n'a pas pu
    // fermer ses sessions : l'appelant le note au journal technique.
    public async Task<bool> CloseAccessesAsync(User account, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        await bankRevocation.RevokeAccountConnectionsAsync(account.Id, ipAddress, cancellationToken);

        try
        {
            await keycloakAccounts.LogOutEverywhereAsync(account.KeycloakSubject, cancellationToken);
            return true;
        }
        catch (KeycloakUnavailableException)
        {
            return false;
        }
    }
}
