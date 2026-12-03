using WalletFlow.Application.AccountSettings;
using WalletFlow.Application.Configuration;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.Security;
using WalletFlow.Application.TwoFactorAuthentication;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.NotificationsAndSupport;
using WalletFlow.Domain.UsersAndSecurity;
using static WalletFlow.Application.Emails.EmailRequestFields;

namespace WalletFlow.Application.Emails;

// Prépare l'e-mail de la file qui porte un lien à usage unique : le lien du support qui désactive la double authentification
// (SS §2 et §9). Les autres liens (confirmation, récupération, déblocage, changement d'adresse) sont ceux de Keycloak. Le lien est
// créé au moment de l'essai : la file n'en garde aucun, et le lien d'un nouvel essai remplace celui de l'essai raté.
public class LinkEmailPreparation
{
    private readonly IUserAccountRepository accountRepository;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly ISecureTokenGenerator tokenGenerator;
    private readonly ITwoFactorLinkEmails linkEmails;
    private readonly PublicWebsiteSettings websiteSettings;
    private readonly TimeProvider clock;

    // Reçoit l'accès aux comptes, les comptes de Keycloak, le créateur de jetons, le texte de l'e-mail, l'adresse du site et
    // l'horloge.
    public LinkEmailPreparation(
        IUserAccountRepository accountRepository,
        IKeycloakAccounts keycloakAccounts,
        ISecureTokenGenerator tokenGenerator,
        ITwoFactorLinkEmails linkEmails,
        PublicWebsiteSettings websiteSettings,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.keycloakAccounts = keycloakAccounts;
        this.tokenGenerator = tokenGenerator;
        this.linkEmails = linkEmails;
        this.websiteSettings = websiteSettings;
        this.clock = clock;
    }

    // Prépare le lien du support qui désactive la double authentification, à l'adresse actuelle du compte. Un compte effacé,
    // ou dont la double authentification est déjà désactivée, ne reçoit rien : il n'y a plus rien à désactiver.
    public async Task<EmailToSend> PrepareTwoFactorLinkAsync(EmailRequest request, CancellationToken cancellationToken = default)
    {
        var account = await accountRepository.FindByIdAsync(ReadUserId(request), cancellationToken);

        // La double authentification est chez Keycloak : une panne de Keycloak laisse la demande dans la file.
        if (account == null || (await keycloakAccounts.FindAsync(account.KeycloakSubject, cancellationToken))?.IsTwoFactorEnabled != true)
        {
            return EmailToSend.Nothing(request.UserId);
        }

        var linkToken = await ReplaceLinkAsync(
            account.Id,
            EmailTokenType.TwoFactorDeactivation,
            EmailTokenValidityDurations.TwoFactorDeactivationLink,
            cancellationToken);
        var linkEmail = linkEmails.CreateTwoFactorDeactivationLinkEmail(
            account.Email,
            websiteSettings.BuildLink("/disable-two-factor", linkToken.Token),
            websiteSettings.BuildSupportPageAddress());

        return EmailToSend.Send(linkEmail, account.Id);
    }

    // Tire un nouveau jeton et remplace l'ancien lien du même type, qui ne marche plus (SS §2). Seule l'empreinte va en base.
    private async Task<GeneratedSecureToken> ReplaceLinkAsync(Guid accountId, EmailTokenType linkType, TimeSpan validity, CancellationToken cancellationToken = default)
    {
        var linkToken = tokenGenerator.GenerateToken();

        await accountRepository.ReplaceTokenAsync(
            new EmailToken(linkType, linkToken.Hash, clock.GetUtcNow().UtcDateTime + validity, accountId),
            cancellationToken);

        return linkToken;
    }
}
