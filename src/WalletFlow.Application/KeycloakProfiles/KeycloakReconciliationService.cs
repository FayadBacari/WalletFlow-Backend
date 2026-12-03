using WalletFlow.Application.AccountDeletion;
using WalletFlow.Application.Persistence;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.KeycloakProfiles;

// Cas d'utilisation de la tâche de nuit : remet d'accord la base et Keycloak. Les comptes se lisent chez Keycloak par pages de
// 200, en un seul parcours, qui sert à trois choses :
// - recopier l'adresse de chaque compte dont la copie en base a changé (D9). Un jeton la recopie déjà à chaque requête ; ce
//   passage rattrape ceux qui n'ouvrent pas l'application, pour que leurs e-mails partent à la bonne adresse et que l'ancienne
//   soit prévenue (GR Compte). Une adresse refusée par les règles de l'API garde l'ancienne copie, et le résultat la signale ;
// - effacer chez Keycloak les inscriptions abandonnées après le clic sur le lien depuis 7 jours (GR Auth) ;
// - effacer les profils dont le compte Keycloak n'existe plus, par exemple effacé à la main dans la console de Keycloak.
// Les effacements attendent la fin du parcours : effacer pendant la lecture décalerait les pages suivantes.
public class KeycloakReconciliationService
{
    // Taille d'une page de comptes lue chez Keycloak.
    public const int PageSize = 200;

    // Une inscription dont l'adresse est confirmée, mais sans mot de passe choisi, est effacée 7 jours après (GR Auth).
    public static readonly TimeSpan AbandonedSignupLifetime = TimeSpan.FromDays(7);

    // Au plus 500 inscriptions abandonnées effacées par passage : le suivant reprendra la suite.
    public const int MaximumSignupDeletionsPerPass = 500;

    // Un profil n'est cherché chez Keycloak qu'un jour après sa création : un profil plus récent, créé pendant le parcours, n'est
    // pas encore dans la liste lue, et la création d'un profil vérifie déjà que son compte existe.
    public static readonly TimeSpan OrphanMinimumAge = TimeSpan.FromDays(1);

    // Au-delà de 10 profils sans compte en une nuit, aucun n'est effacé : c'est plus sûrement un Keycloak mal réglé (autre
    // realm, base vide) qu'une vague d'effacements à la main. Le résultat le signale, pour qu'une personne regarde.
    public const int MaximumOrphansPerPass = 10;

    private readonly IKeycloakAccounts keycloakAccounts;
    private readonly IUserAccountRepository accountRepository;
    private readonly DatabaseChangesSavingService savingService;
    private readonly KeycloakEmailCopy emailCopy;
    private readonly AccountErasureService erasureService;
    private readonly TimeProvider clock;

    // Reçoit les comptes de Keycloak, l'accès aux profils, l'enregistrement, la copie d'adresse, l'effacement et l'horloge.
    public KeycloakReconciliationService(
        IKeycloakAccounts keycloakAccounts,
        IUserAccountRepository accountRepository,
        DatabaseChangesSavingService savingService,
        KeycloakEmailCopy emailCopy,
        AccountErasureService erasureService,
        TimeProvider clock)
    {
        this.keycloakAccounts = keycloakAccounts;
        this.accountRepository = accountRepository;
        this.savingService = savingService;
        this.emailCopy = emailCopy;
        this.erasureService = erasureService;
        this.clock = clock;
    }

    // Parcourt tous les comptes de Keycloak, puis efface ce qui doit l'être. Une panne de Keycloak lève
    // KeycloakUnavailableException : ce qui est déjà fait reste fait, et rien n'est effacé sur une liste incomplète.
    public async Task<KeycloakReconciliationResult> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        var passStart = clock.GetUtcNow().UtcDateTime;
        var result = new KeycloakReconciliationResult();
        var listedSubjects = new HashSet<Guid>();
        var abandonedSignups = new List<Guid>();

        for (var first = 0; ; first += PageSize)
        {
            var page = await keycloakAccounts.ListAsync(first, PageSize, cancellationToken);
            var copies = await accountRepository.FindEmailCopiesAsync(page.Select(account => account.Subject).ToList(), cancellationToken);

            foreach (var account in page)
            {
                listedSubjects.Add(account.Subject);

                if (copies.TryGetValue(account.Subject, out var copy))
                {
                    await CopyEmailAsync(account, copy, result, cancellationToken);
                }
                else if (IsAbandonedSignup(account, passStart) && abandonedSignups.Count < MaximumSignupDeletionsPerPass)
                {
                    abandonedSignups.Add(account.Subject);
                }
            }

            if (page.Count < PageSize)
            {
                break;
            }
        }

        foreach (var subject in abandonedSignups)
        {
            if (await DeleteAbandonedSignupAsync(subject, passStart, cancellationToken))
            {
                result.DeletedSignups = result.DeletedSignups + 1;
            }
        }

        await EraseOrphansAsync(listedSubjects, passStart, result, cancellationToken);

        return result;
    }

    // Recopie l'adresse confirmée de ce compte si elle diffère de la copie de son profil. Une adresse que les règles de l'API
    // refusent laisse l'ancienne copie, et le résultat la signale.
    private async Task CopyEmailAsync(KeycloakListedAccount account, string copy, KeycloakReconciliationResult result, CancellationToken cancellationToken = default)
    {
        if (!account.IsEmailConfirmed || account.Email == null || copy == account.Email)
        {
            return;
        }

        if (!EmailAddressRules.IsValid(EmailAddressRules.Normalize(account.Email)))
        {
            result.RefusedEmails.Add(account.Subject);
            return;
        }

        if (await UpdateAsync(account, cancellationToken))
        {
            result.CopiedEmails = result.CopiedEmails + 1;
        }
    }

    // Recopie l'adresse de ce compte dans son profil, relu à chaque passage : une requête du même compte a pu la recopier entre
    // la lecture de la page et ce passage, et l'ancienne adresse n'est prévenue qu'une fois.
    private async Task<bool> UpdateAsync(KeycloakListedAccount account, CancellationToken cancellationToken = default)
    {
        return await savingService.SaveWithRetriesAsync(
            async () =>
            {
                var profile = await accountRepository.FindByKeycloakSubjectAsync(account.Subject, cancellationToken);
                if (profile == null
                    || !await emailCopy.PrepareUpdateAsync(profile, account.Email, account.IsEmailConfirmed, null, clock.GetUtcNow().UtcDateTime, cancellationToken))
                {
                    return PreparedChanges<bool>.NothingToSave(false);
                }

                return PreparedChanges<bool>.SaveThenReturn(true);
            },
            false,
            cancellationToken);
    }

    // Vrai si la liste montre une inscription abandonnée après le clic depuis 7 jours : adresse confirmée, mot de passe attendu.
    private static bool IsAbandonedSignup(KeycloakListedAccount account, DateTime now)
    {
        return account.IsEmailConfirmed && account.IsAwaitingPassword && account.CreatedAt <= now - AbandonedSignupLifetime;
    }

    // Efface l'inscription abandonnée, relue juste avant : elle doit n'avoir toujours aucun moyen de connexion, ni de profil. Un
    // mot de passe choisi entre la liste et ce passage garde le compte.
    private async Task<bool> DeleteAbandonedSignupAsync(Guid subject, DateTime now, CancellationToken cancellationToken = default)
    {
        var account = await keycloakAccounts.FindAsync(subject, cancellationToken);
        if (account == null
            || !account.IsEmailConfirmed
            || account.HasCredentials
            || account.CreatedAt > now - AbandonedSignupLifetime
            || await accountRepository.FindByKeycloakSubjectAsync(subject, cancellationToken) != null)
        {
            return false;
        }

        await keycloakAccounts.DeleteAsync(subject, cancellationToken);
        return true;
    }

    // Efface les profils créés depuis au moins un jour dont le compte n'est plus dans la liste de Keycloak, chacun après une
    // relecture qui dit que Keycloak ne le connaît plus. Une liste vide, ou plus de 10 profils absents, n'efface rien.
    private async Task EraseOrphansAsync(HashSet<Guid> listedSubjects, DateTime passStart, KeycloakReconciliationResult result, CancellationToken cancellationToken = default)
    {
        if (listedSubjects.Count == 0)
        {
            return;
        }

        var profiles = await accountRepository.FindKeycloakProfilesCreatedBeforeAsync(passStart - OrphanMinimumAge, cancellationToken);
        var orphans = profiles.Where(profile => !listedSubjects.Contains(profile.Key)).ToList();
        if (orphans.Count > MaximumOrphansPerPass)
        {
            result.OrphansLeft = orphans.Count;
            return;
        }

        foreach (var orphan in orphans)
        {
            if (await erasureService.EraseOrphanAsync(orphan.Value, orphan.Key, cancellationToken))
            {
                result.ErasedProfiles = result.ErasedProfiles + 1;
            }
        }
    }
}

// Ce qu'a fait un passage de la tâche de nuit.
public sealed class KeycloakReconciliationResult
{
    // Les adresses recopiées dans les profils.
    public int CopiedEmails { get; set; }

    // Les inscriptions abandonnées effacées chez Keycloak.
    public int DeletedSignups { get; set; }

    // Les profils effacés parce que leur compte Keycloak n'existe plus.
    public int ErasedProfiles { get; set; }

    // Les comptes Keycloak dont l'adresse confirmée est refusée par les règles de l'API : leur profil garde l'ancienne copie.
    public List<Guid> RefusedEmails { get; } = new List<Guid>();

    // Le nombre de profils sans compte laissés en place parce qu'ils dépassent le plafond ; 0 sinon.
    public int OrphansLeft { get; set; }
}
