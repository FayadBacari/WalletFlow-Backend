using System.Net;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation : l'utilisateur d'un compte Keycloak voit ses passkeys et en retire une (GR Auth). Keycloak ne les retire plus
// lui-même : son action delete_credential, coupée, retirait aussi l'application d'authentification seule, en laissant les codes de
// secours. L'API ne retire ici qu'une passkey, par son compte de service. Comme pour la désactivation de la double
// authentification, l'identité se confirme par une connexion à Keycloak de moins de 5 minutes, et le journal note le retrait.
public class KeycloakPasskeyService
{
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly IUserAccountRepository accountRepository;
    private readonly SecurityJournalService securityJournal;
    private readonly TimeProvider clock;

    // Reçoit les comptes de Keycloak, l'accès aux comptes, le journal de sécurité et l'horloge.
    public KeycloakPasskeyService(
        IKeycloakAccounts keycloakAccounts,
        IUserAccountRepository accountRepository,
        SecurityJournalService securityJournal,
        TimeProvider clock)
    {
        this.keycloakAccounts = keycloakAccounts;
        this.accountRepository = accountRepository;
        this.securityJournal = securityJournal;
        this.clock = clock;
    }

    // Donne les passkeys du compte, de la plus ancienne à la plus récente, ou null si le compte n'existe plus dans la base. Une
    // panne de Keycloak lève KeycloakUnavailableException.
    public async Task<List<KeycloakPasskey>?> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);
        if (account == null)
        {
            return null;
        }

        return await keycloakAccounts.ListPasskeysAsync(account.KeycloakSubject, cancellationToken);
    }

    // Retire cette passkey du compte, si sa connexion à Keycloak est récente, puis le note au journal. Seule une passkey de ce
    // compte peut partir : l'identifiant d'un autre moyen de connexion, ou d'un autre compte, donne NotFound. Le journal s'écrit
    // sans jeton d'annulation : un client qui raccroche après le retrait ne peut pas en effacer la trace. Une panne de Keycloak
    // lève KeycloakUnavailableException, sans rien retirer.
    public async Task<KeycloakPasskeyRemovalResult> RemoveAsync(
        Guid userId,
        Guid passkeyId,
        DateTime keycloakLoginAt,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(userId, cancellationToken);
        if (account == null)
        {
            return new KeycloakPasskeyRemovalResult.AccountGone();
        }

        if (!RecentLoginRules.IsRecent(keycloakLoginAt, clock.GetUtcNow().UtcDateTime))
        {
            return new KeycloakPasskeyRemovalResult.ReauthenticationRequired();
        }

        if (!await keycloakAccounts.RemovePasskeyAsync(account.KeycloakSubject, passkeyId, cancellationToken))
        {
            return new KeycloakPasskeyRemovalResult.NotFound();
        }

        await securityJournal.SaveEventNowAsync(SecurityEventType.PasskeyRemoval, SecurityEventResult.Success, userId, ipAddress);

        return new KeycloakPasskeyRemovalResult.Removed();
    }
}
