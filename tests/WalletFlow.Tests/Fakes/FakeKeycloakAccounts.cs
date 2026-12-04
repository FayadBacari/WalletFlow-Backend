using System.Collections.Concurrent;
using WalletFlow.Application.KeycloakProfiles;

namespace WalletFlow.Tests.Fakes;

// Un faux Keycloak en mémoire : des comptes avec leur état et leur mot de passe, et chaque appel noté pour les tests. IsDown
// simule une panne : chaque appel lève alors KeycloakUnavailableException, comme le vrai client.
public sealed class FakeKeycloakAccounts : IKeycloakAccounts
{
    private readonly ConcurrentDictionary<Guid, FakeAccount> accounts = new ConcurrentDictionary<Guid, FakeAccount>();

    public bool IsDown { get; set; }

    public ConcurrentQueue<Guid> LoggedOut { get; } = new ConcurrentQueue<Guid>();
    public ConcurrentQueue<Guid> Deleted { get; } = new ConcurrentQueue<Guid>();
    public ConcurrentQueue<Guid> Unlocked { get; } = new ConcurrentQueue<Guid>();
    public ConcurrentQueue<Guid> TwoFactorRemoved { get; } = new ConcurrentQueue<Guid>();

    // Les passkeys retirées, par leur identifiant, dans l'ordre.
    public ConcurrentQueue<Guid> PasskeysRemoved { get; } = new ConcurrentQueue<Guid>();
    public ConcurrentQueue<string> PasswordChecks { get; } = new ConcurrentQueue<string>();

    // Des comptes que la liste des non confirmés donne quand même, comme une liste lue juste avant leur confirmation.
    public ConcurrentQueue<Guid> ListedAsUnconfirmed { get; } = new ConcurrentQueue<Guid>();

    // Les connexions par code de secours que les événements de Keycloak donnent, ajoutées par les tests.
    public ConcurrentQueue<KeycloakRecoveryCodeLogin> RecoveryCodeLogins { get; } = new ConcurrentQueue<KeycloakRecoveryCodeLogin>();

    // Chaque date depuis laquelle les connexions par code de secours ont été lues.
    public ConcurrentQueue<DateTime> RecoveryCodeReads { get; } = new ConcurrentQueue<DateTime>();

    // Les blocages que Keycloak garde dans ses événements, avec leur moment ; les tests en ajoutent.
    public ConcurrentQueue<DateTime> Lockouts { get; } = new ConcurrentQueue<DateTime>();

    // Les sujets lus un par un (FindAsync), dans l'ordre : un test vérifie qu'un compte est relu avant d'être effacé.
    public ConcurrentQueue<Guid> Reads { get; } = new ConcurrentQueue<Guid>();

    // L'attente de chaque lecture d'un compte (FindAsync) : un test de course la règle pour que des requêtes simultanées lisent
    // toutes avant qu'une seule écrive.
    public TimeSpan ReadDelay { get; set; }

    // Les comptes que la liste saute, comme le ferait une page décalée par un effacement pendant le parcours : FindAsync les
    // trouve quand même.
    public ConcurrentDictionary<Guid, bool> HiddenFromList { get; } = new ConcurrentDictionary<Guid, bool>();

    // Ajoute un compte au faux Keycloak, et le rend.
    public FakeAccount Add(Guid subject, string email, bool isEmailConfirmed = true, string password = "Mot-De-Passe-Keycloak-1", DateTime? createdAt = null)
    {
        var account = new FakeAccount
        {
            Subject = subject,
            Email = email,
            IsEmailConfirmed = isEmailConfirmed,
            Password = password,
            PasswordSetAt = DateTime.UtcNow.AddDays(-30),
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        accounts[subject] = account;
        return account;
    }

    // Donne le compte de ce sujet, ou null.
    public FakeAccount? Get(Guid subject)
    {
        return accounts.TryGetValue(subject, out var account) ? account : null;
    }

    // Lit l'état du compte, après l'attente réglée.
    public async Task<KeycloakAccount?> FindAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        Reads.Enqueue(keycloakSubject);
        var state = Get(keycloakSubject)?.ToState();
        if (ReadDelay > TimeSpan.Zero)
        {
            await Task.Delay(ReadDelay, cancellationToken);
        }

        return state;
    }

    // Cherche le compte de cette adresse exacte.
    public Task<KeycloakAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        var account = accounts.Values.FirstOrDefault(candidate => string.Equals(candidate.Email, email, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(account?.ToState());
    }

    // Note la fermeture des sessions.
    public Task LogOutEverywhereAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        LoggedOut.Enqueue(keycloakSubject);
        return Task.CompletedTask;
    }

    // Efface le compte, et note l'effacement.
    public Task DeleteAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        accounts.TryRemove(keycloakSubject, out _);
        Deleted.Enqueue(keycloakSubject);
        return Task.CompletedTask;
    }

    // Lève le blocage, et le note.
    public Task UnlockAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        if (Get(keycloakSubject) is FakeAccount account)
        {
            account.IsLocked = false;
        }

        Unlocked.Enqueue(keycloakSubject);
        return Task.CompletedTask;
    }

    // Retire la double authentification, et le note.
    public Task RemoveTwoFactorAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        if (Get(keycloakSubject) is FakeAccount account)
        {
            account.IsTwoFactorEnabled = false;
            account.TwoFactorEnabledAt = null;
        }

        TwoFactorRemoved.Enqueue(keycloakSubject);
        return Task.CompletedTask;
    }

    // Donne les passkeys du compte, de la plus ancienne à la plus récente.
    public Task<List<KeycloakPasskey>> ListPasskeysAsync(Guid keycloakSubject, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        var passkeys = Get(keycloakSubject)?.Passkeys.Values.OrderBy(passkey => passkey.CreatedAt).ToList();
        return Task.FromResult(passkeys ?? new List<KeycloakPasskey>());
    }

    // Retire la passkey si le compte l'a encore, et note le retrait : de deux retraits simultanés, un seul réussit.
    public Task<bool> RemovePasskeyAsync(Guid keycloakSubject, Guid passkeyId, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        if (Get(keycloakSubject) is not FakeAccount account || !account.Passkeys.TryRemove(passkeyId, out _))
        {
            return Task.FromResult(false);
        }

        PasskeysRemoved.Enqueue(passkeyId);
        return Task.FromResult(true);
    }

    // Compare le mot de passe, et note la vérification.
    public Task<bool> IsPasswordRightAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        PasswordChecks.Enqueue(email);
        var account = accounts.Values.FirstOrDefault(candidate => string.Equals(candidate.Email, email, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(account != null && !account.IsLocked && account.Password == password);
    }

    // Donne les comptes non confirmés créés avant la limite, puis ceux de ListedAsUnconfirmed, au plus maximum.
    public Task<List<Guid>> FindUnconfirmedCreatedBeforeAsync(DateTime limit, int maximum, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        return Task.FromResult(accounts.Values
            .Where(account => !account.IsEmailConfirmed && account.CreatedAt < limit)
            .Select(account => account.Subject)
            .Concat(ListedAsUnconfirmed)
            .Distinct()
            .Take(maximum)
            .ToList());
    }

    // Compte les comptes non confirmés.
    public Task<int> CountUnconfirmedAsync(CancellationToken cancellationToken = default)
    {
        FailIfDown();
        return Task.FromResult(accounts.Values.Count(account => !account.IsEmailConfirmed));
    }

    // Donne une page des comptes, rangés par identifiant pour que les pages se suivent.
    public Task<List<KeycloakListedAccount>> ListAsync(int first, int maximum, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        return Task.FromResult(accounts.Values
            .Where(account => !HiddenFromList.ContainsKey(account.Subject))
            .OrderBy(account => account.Subject)
            .Skip(first)
            .Take(maximum)
            .Select(account => new KeycloakListedAccount
            {
                Subject = account.Subject,
                Email = account.Email,
                IsEmailConfirmed = account.IsEmailConfirmed,
                CreatedAt = account.CreatedAt,
                IsAwaitingPassword = account.IsAwaitingPassword
            })
            .ToList());
    }

    // Compte les blocages depuis cette date.
    public Task<int> CountLockoutsSinceAsync(DateTime since, CancellationToken cancellationToken = default)
    {
        FailIfDown();
        return Task.FromResult(Lockouts.Count(lockout => lockout >= since));
    }

    // Donne les connexions par code de secours depuis cette date, de la plus ancienne à la plus récente.
    public Task<List<KeycloakRecoveryCodeLogin>> FindRecoveryCodeLoginsAsync(DateTime since, CancellationToken cancellationToken = default)
    {
        RecoveryCodeReads.Enqueue(since);
        FailIfDown();
        return Task.FromResult(RecoveryCodeLogins.Where(login => login.At >= since).OrderBy(login => login.At).ToList());
    }

    // Simule une panne de Keycloak.
    private void FailIfDown()
    {
        if (IsDown)
        {
            throw new KeycloakUnavailableException("Faux Keycloak en panne.");
        }
    }

    // Un compte du faux Keycloak, modifiable par les tests.
    public sealed class FakeAccount
    {
        public required Guid Subject { get; init; }
        public required string Email { get; set; }
        public required bool IsEmailConfirmed { get; set; }
        public required string Password { get; set; }
        public bool IsLocked { get; set; }
        public bool IsTwoFactorEnabled { get; set; }

        // La date d'activation de la double authentification ; sans date, une double authentification activée date de 1970.
        public DateTime? TwoFactorEnabledAt { get; set; }

        // Une application d'authentification que Keycloak donnerait sans date d'ajout : le vrai client ne date alors pas l'activation.
        public bool IsTwoFactorUndated { get; set; }
        public DateTime? PasswordSetAt { get; set; }

        // Les passkeys du compte, par leur identifiant.
        public ConcurrentDictionary<Guid, KeycloakPasskey> Passkeys { get; } = new ConcurrentDictionary<Guid, KeycloakPasskey>();
        public required DateTime CreatedAt { get; init; }

        // Une inscription abandonnée après le clic : Keycloak attend le mot de passe, et le compte n'a aucun moyen de connexion.
        public bool IsAwaitingPassword { get; set; }
        public bool HasCredentials { get; set; } = true;

        // Donne l'état tel que le vrai client le lit.
        public KeycloakAccount ToState()
        {
            return new KeycloakAccount
            {
                Subject = Subject,
                Email = Email,
                IsEmailConfirmed = IsEmailConfirmed,
                IsLocked = IsLocked,
                IsTwoFactorEnabled = IsTwoFactorEnabled,
                TwoFactorEnabledAt = IsTwoFactorEnabled && !IsTwoFactorUndated ? TwoFactorEnabledAt ?? DateTime.UnixEpoch : null,
                PasswordSetAt = PasswordSetAt,
                HasCredentials = HasCredentials,
                CreatedAt = CreatedAt
            };
        }
    }
}
