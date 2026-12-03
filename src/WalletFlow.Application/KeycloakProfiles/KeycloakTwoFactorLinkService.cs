using System.Net;
using WalletFlow.Application.Emails;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.Security;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation : le lien du support désactive la double authentification d'un compte (GR Auth). Le lien demande le mot de
// passe, 5 essais au plus, et ne marche que si le mot de passe a au moins 7 jours.
// Le mot de passe est vérifié par Keycloak, sans code ; puis Keycloak retire l'application et les codes de secours, et ferme
// toutes les sessions du compte. L'alerte « double authentification désactivée » part par la file d'e-mails.
public class KeycloakTwoFactorLinkService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly DatabaseChangesSavingService savingService;
    private readonly ISecureTokenGenerator tokenGenerator;
    private readonly IEmailRequestRepository emailRequests;
    private readonly SecurityJournalService securityJournal;
    private readonly TimeProvider clock;

    // Reçoit les outils dont le lien a besoin.
    public KeycloakTwoFactorLinkService(
        IUserAccountRepository accountRepository,
        IKeycloakAccounts keycloakAccounts,
        DatabaseChangesSavingService savingService,
        ISecureTokenGenerator tokenGenerator,
        IEmailRequestRepository emailRequests,
        SecurityJournalService securityJournal,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.keycloakAccounts = keycloakAccounts;
        this.savingService = savingService;
        this.tokenGenerator = tokenGenerator;
        this.emailRequests = emailRequests;
        this.securityJournal = securityJournal;
        this.clock = clock;
    }

    // Désactive la double authentification du compte du lien, si le mot de passe est le bon.
    public async Task<TwoFactorSupportLinkResult> DeactivateAsync(
        string linkToken,
        string password,
        IPAddress? ipAddress,
        CancellationToken cancellationToken = default)
    {
        var tokenHash = tokenGenerator.HashToken(linkToken);
        var token = await accountRepository.FindTokenAsync(tokenHash, EmailTokenType.TwoFactorDeactivation, cancellationToken);
        var account = token == null ? null : await accountRepository.FindByIdAsync(token.UserId, cancellationToken);
        if (account == null)
        {
            return new TwoFactorSupportLinkResult.LinkNoLongerValid();
        }

        var keycloakSubject = account.KeycloakSubject;

        // L'essai compte même si le client raccroche : il ne peut pas essayer plus de 5 mots de passe en abandonnant ses requêtes.
        var attempt = await savingService.SaveWithRetriesAsync(
            () => PrepareTryAsync(tokenHash, CancellationToken.None),
            PasswordTry.Refused(new TwoFactorSupportLinkResult.LinkNoLongerValid()),
            CancellationToken.None);

        if (attempt.Refusal != null)
        {
            return attempt.Refusal;
        }

        if (!await keycloakAccounts.IsPasswordRightAsync(attempt.Email, PasswordText.ToComposedForm(password), cancellationToken))
        {
            await securityJournal.SaveEventNowAsync(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Failure, account.Id, ipAddress);

            return attempt.WasLastTry ? new TwoFactorSupportLinkResult.LinkCancelled() : new TwoFactorSupportLinkResult.WrongPassword();
        }

        await keycloakAccounts.RemoveTwoFactorAsync(keycloakSubject, cancellationToken);
        await keycloakAccounts.LogOutEverywhereAsync(keycloakSubject, cancellationToken);
        await savingService.SaveWithRetriesAsync(() => PrepareUseAsync(tokenHash, ipAddress, cancellationToken), false, cancellationToken);

        return new TwoFactorSupportLinkResult.Deactivated();
    }

    // Un passage : relit le lien et son compte, vérifie chez Keycloak la double authentification et l'âge du mot de passe, puis
    // compte l'essai. Le lien est réécrit avec sa version : deux essais simultanés comptent l'un après l'autre.
    private async Task<PreparedChanges<PasswordTry>> PrepareTryAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var token = await accountRepository.FindTokenAsync(tokenHash, EmailTokenType.TwoFactorDeactivation, cancellationToken);
        var account = token == null || !token.CanBeUsedAt(now) || !token.HasPasswordTriesLeft()
            ? null
            : await accountRepository.FindByIdAsync(token.UserId, cancellationToken);
        var state = account == null ? null : await keycloakAccounts.FindAsync(account.KeycloakSubject, cancellationToken);

        if (token == null || state == null || !state.IsTwoFactorEnabled || state.Email == null)
        {
            return PreparedChanges<PasswordTry>.NothingToSave(PasswordTry.Refused(new TwoFactorSupportLinkResult.LinkNoLongerValid()));
        }

        if (state.PasswordSetAt == null || !TwoFactorAuthenticationRules.IsPasswordOldEnoughForSupportLink(state.PasswordSetAt, now))
        {
            return PreparedChanges<PasswordTry>.NothingToSave(PasswordTry.Refused(new TwoFactorSupportLinkResult.PasswordChangedRecently()));
        }

        token.CountPasswordTry();

        return PreparedChanges<PasswordTry>.SaveThenReturn(new PasswordTry { Email = state.Email, WasLastTry = !token.HasPasswordTriesLeft() });
    }

    // Un passage : marque le lien utilisé, avec l'alerte et l'événement du journal. La double authentification est déjà retirée
    // chez Keycloak : même un lien qui vient de servir ailleurs ne la remet pas.
    private async Task<PreparedChanges<bool>> PrepareUseAsync(string tokenHash, IPAddress? ipAddress, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var token = await accountRepository.FindTokenAsync(tokenHash, EmailTokenType.TwoFactorDeactivation, cancellationToken);
        if (token == null || !token.CanBeUsedAt(now))
        {
            return PreparedChanges<bool>.NothingToSave(false);
        }

        token.MarkAsUsed(now);
        emailRequests.PrepareRequest(EmailRequest.ForTwoFactorDeactivation(token.UserId, now));
        securityJournal.PrepareEvent(SecurityEventType.TwoFactorDeactivation, SecurityEventResult.Success, token.UserId, ipAddress);

        return PreparedChanges<bool>.SaveThenReturn(true);
    }

    // Un essai compté : l'adresse du compte chez Keycloak, ou la raison du refus.
    private sealed class PasswordTry
    {
        public TwoFactorSupportLinkResult? Refusal { get; init; }
        public string Email { get; init; } = string.Empty;

        // Vrai si cet essai était le 5e : le lien n'en a plus.
        public bool WasLastTry { get; init; }

        // Un essai qui n'est pas compté, pour cette raison.
        public static PasswordTry Refused(TwoFactorSupportLinkResult refusal)
        {
            return new PasswordTry { Refusal = refusal };
        }
    }
}
