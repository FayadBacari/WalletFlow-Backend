using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation : à sa première connexion par Keycloak, la personne accepte les CGU et déclare être majeure ; son espace
// WalletFlow naît alors, avec les 8 catégories par défaut (GR Auth). L'adresse et sa confirmation viennent du jeton, jamais de
// la requête. Deux premières requêtes simultanées ne créent qu'un profil : la seconde bute sur l'identifiant Keycloak, unique
// en base, relit, et trouve celui de la première. Avant de créer, Keycloak confirme que le compte existe encore : un jeton
// survit jusqu'à 5 minutes à l'effacement de son compte.
public class KeycloakProfileCreationService
{
    private readonly IUserAccountRepository accountRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly TimeProvider clock;

    // Reçoit les outils dont la création a besoin.
    public KeycloakProfileCreationService(
        IUserAccountRepository accountRepository,
        DatabaseChangesSavingService savingService,
        IKeycloakAccounts keycloakAccounts,
        TimeProvider clock)
    {
        this.accountRepository = accountRepository;
        this.savingService = savingService;
        this.keycloakAccounts = keycloakAccounts;
        this.clock = clock;
    }

    // Crée le profil du compte Keycloak, ou retrouve celui qui existe déjà. email et isEmailConfirmed sont lus dans le jeton ;
    // termsAccepted dit si les deux cases (CGU et majorité) sont cochées.
    public async Task<KeycloakProfileCreationResult> CreateAsync(
        Guid keycloakSubject,
        string? email,
        bool isEmailConfirmed,
        bool termsAccepted,
        CancellationToken cancellationToken = default)
    {
        if (!termsAccepted)
        {
            return new KeycloakProfileCreationResult.TermsRefused();
        }

        if (!isEmailConfirmed)
        {
            return new KeycloakProfileCreationResult.EmailNotConfirmed();
        }

        var normalizedEmail = email == null ? null : EmailAddressRules.Normalize(email);
        if (normalizedEmail == null || !EmailAddressRules.IsValid(normalizedEmail))
        {
            return new KeycloakProfileCreationResult.EmailInvalid();
        }

        var termsAcceptance = new TermsAcceptance(TermsOfUse.CurrentVersion, clock.GetUtcNow().UtcDateTime);

        return await savingService.SaveWithRetriesAsync(
            () => PrepareCreationAsync(keycloakSubject, normalizedEmail, termsAcceptance, cancellationToken),
            new KeycloakProfileCreationResult.NotSaved(),
            cancellationToken);
    }

    // Un passage : cherche le profil du compte Keycloak, puis l'adresse, vérifie que le compte existe chez Keycloak, puis prépare
    // le profil et ses catégories. Une panne de Keycloak lève KeycloakUnavailableException : rien n'est créé.
    private async Task<PreparedChanges<KeycloakProfileCreationResult>> PrepareCreationAsync(
        Guid keycloakSubject,
        string email,
        TermsAcceptance termsAcceptance,
        CancellationToken cancellationToken = default)
    {
        var existingProfile = await accountRepository.FindByKeycloakSubjectAsync(keycloakSubject, cancellationToken);
        if (existingProfile != null)
        {
            return PreparedChanges<KeycloakProfileCreationResult>.NothingToSave(
                new KeycloakProfileCreationResult.Ready { UserId = existingProfile.Id, IsNew = false });
        }

        // Cette lecture suit celle du profil : l'effacement passe par Keycloak avant la base, donc un profil déjà effacé ici a
        // aussi perdu son compte Keycloak, et son jeton encore valable ne le recrée pas vide.
        if (await keycloakAccounts.FindAsync(keycloakSubject, cancellationToken) == null)
        {
            return PreparedChanges<KeycloakProfileCreationResult>.NothingToSave(new KeycloakProfileCreationResult.KeycloakAccountMissing());
        }

        var profile = new User(keycloakSubject, email, termsAcceptance);
        accountRepository.PrepareNewAccount(profile, DefaultCategories.CreateForUser(profile.Id));

        return PreparedChanges<KeycloakProfileCreationResult>.SaveThenReturn(
            new KeycloakProfileCreationResult.Ready { UserId = profile.Id, IsNew = true });
    }
}
