using WalletFlow.Domain.AccountsAndCategories;
using WalletFlow.Domain.UsersAndSecurity;

namespace WalletFlow.Application.UserAccounts;

// Accès à la base pour les comptes des utilisateurs et leurs liens. Implémenté dans la couche Infrastructure.
// Les objets lus ici sont suivis, et les méthodes « Prepare… » n'écrivent rien : voir IDatabaseUnitOfWork.
public interface IUserAccountRepository
{

    // Cherche un compte par son identifiant. Renvoie null s'il n'existe plus.
    Task<User?> FindByIdAsync(Guid accountId, CancellationToken cancellationToken = default);

    // Cherche le profil relié à ce compte Keycloak. Renvoie null s'il n'y en a pas encore.
    Task<User?> FindByKeycloakSubjectAsync(Guid keycloakSubject, CancellationToken cancellationToken = default);

    // Donne, pour ces comptes Keycloak, l'adresse copiée dans leur profil, sans les suivre. Un compte sans profil n'y est pas.
    Task<Dictionary<Guid, string>> FindEmailCopiesAsync(IReadOnlyCollection<Guid> keycloakSubjects, CancellationToken cancellationToken = default);

    // Donne les profils Keycloak créés avant cette date, sans les suivre : l'identifiant du profil pour chaque compte Keycloak. Un
    // profil est créé quand son compte accepte les CGU (GR Auth) : leur date sert de date de création.
    Task<Dictionary<Guid, Guid>> FindKeycloakProfilesCreatedBeforeAsync(DateTime createdBefore, CancellationToken cancellationToken = default);

    // Cherche un jeton de ce type par son empreinte. Renvoie null s'il n'existe pas : un lien ne sert jamais à un autre usage.
    Task<EmailToken?> FindTokenAsync(string tokenHash, EmailTokenType tokenType, CancellationToken cancellationToken = default);

    // Prépare l'ajout du nouvel utilisateur et de ses catégories (MPD §3). L'enregistrement échoue si une autre inscription
    // vient de prendre la même adresse : rien n'est alors enregistré.
    void PrepareNewAccount(User newAccount, List<Category> categories);

    // Efface tout de suite l'ancien jeton du même type et du même compte, puis enregistre le nouveau : l'ancien lien ne marche plus (SS §2).
    Task ReplaceTokenAsync(EmailToken newToken, CancellationToken cancellationToken = default);

    // Prépare l'effacement des liens de récupération, de déblocage et de désactivation de la double authentification du compte,
    // à la confirmation d'une nouvelle adresse : ils sont partis vers l'ancienne (SS §2).
    Task PrepareOldAddressLinksRemovalAsync(Guid accountId, CancellationToken cancellationToken = default);

    // Demande que le prochain enregistrement contrôle ce compte même si rien n'y a changé :
    // il échouera si une autre requête a modifié le compte depuis sa lecture.
    void PrepareUnchangedCheck(User account);

    // Prépare l'effacement de tous les liens du compte, quel que soit leur type : la demande de suppression les annule (SS §7).
    Task PrepareAllLinksRemovalAsync(Guid accountId, CancellationToken cancellationToken = default);

    // Donne les comptes dont la suppression est demandée à cette date ou avant, du plus ancien au plus récent : la tâche de
    // fond les efface. Rien n'est suivi.
    Task<List<Guid>> FindAccountsToEraseAsync(DateTime requestedAtOrBefore, CancellationToken cancellationToken = default);

    // Prépare l'effacement définitif de ce compte, lu par cet accès à la base : tout ce qui lui appartient part avec lui, et le
    // journal garde ses événements sans lui (MPD). L'enregistrement échoue si une autre requête l'a changé depuis sa lecture.
    void PrepareErasure(User account);
}
