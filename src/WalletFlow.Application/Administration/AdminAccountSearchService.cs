using System.Net;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Security;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.Administration;

// Cas d'utilisation : l'administrateur retrouve un compte par son adresse exacte, avec son état (GR Admin). Il ne peut pas
// parcourir la liste des utilisateurs. Chaque recherche est notée au journal, avec le compte trouvé : elle montre des données
// personnelles (SS §8, §11).
public class AdminAccountSearchService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly SecurityJournalService securityJournal;

    // Reçoit l'accès aux comptes, les comptes de Keycloak et le journal de sécurité.
    public AdminAccountSearchService(
        IUserAccountRepository accountRepository,
        IKeycloakAccounts keycloakAccounts,
        SecurityJournalService securityJournal)
    {
        this.accountRepository = accountRepository;
        this.keycloakAccounts = keycloakAccounts;
        this.securityJournal = securityJournal;
    }

    // Cherche le compte qui utilise exactement cette adresse, une fois mise en minuscules et sans espaces autour.
    // Une adresse mal formée n'est pas cherchée, et ne laisse rien au journal.
    public async Task<AdminAccountSearchResult> SearchAsync(Guid administratorId, string? typedEmail, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        var email = EmailAddressRules.Normalize(typedEmail ?? string.Empty);

        if (!EmailAddressRules.IsValid(email))
        {
            return new AdminAccountSearchResult.EmailBreaksRules();
        }

        // Le compte qui porte cette adresse chez Keycloak, puis son profil. La copie de l'adresse en base peut avoir un temps de
        // retard sur Keycloak (D9) : elle ne sert pas à trouver un compte.
        var keycloakAccount = await keycloakAccounts.FindByEmailAsync(email, cancellationToken);
        var account = keycloakAccount == null ? null : await accountRepository.FindByKeycloakSubjectAsync(keycloakAccount.Subject, cancellationToken);

        await securityJournal.SaveAdminActionNowAsync(administratorId, account?.Id, ipAddress);

        if (account == null || keycloakAccount == null)
        {
            return keycloakAccount == null
                ? new AdminAccountSearchResult.NotFound()
                : new AdminAccountSearchResult.SignupFound { Signup = AdminSignupView.Create(keycloakAccount, email) };
        }

        return new AdminAccountSearchResult.Found { Account = AdminAccountView.Create(account, keycloakAccount) };
    }
}
