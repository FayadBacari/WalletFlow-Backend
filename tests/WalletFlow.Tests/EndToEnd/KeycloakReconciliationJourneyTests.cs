using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Api.BackgroundTasks;
using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Tests.Infrastructure;
using static WalletFlow.Tests.Api.ApiTestValues;
using static WalletFlow.Tests.EndToEnd.KeycloakJourneySteps;
using static WalletFlow.Tests.EndToEnd.TestAccountCleanup;

namespace WalletFlow.Tests.EndToEnd;

// Attaque la tâche de nuit avec Keycloak (décisions du 2 décembre 2026), sur la vraie base de test : les inscriptions abandonnées
// après le clic depuis 7 jours (GR Auth), les profils dont le compte Keycloak n'existe plus, et les adresses que l'API refuse.
// La copie des adresses est attaquée dans KeycloakSecurityAlertsJourneyTests.
[Collection(RealDatabaseCollection.Name)]
public class KeycloakReconciliationJourneyTests
{
    private const string ErasedSubject = "Ton compte WalletFlow est effacé";

    // Seule l'inscription confirmée, sans moyen de connexion, vieille de 7 jours, est effacée chez Keycloak. Restent : une
    // inscription de 7 jours moins une heure, un compte à qui Keycloak demande de changer un mot de passe qu'il a déjà, une adresse
    // pas confirmée (la tâche horaire s'en charge), et un compte qui a un profil. Un compte trop récent, ou ancien mais normal (un
    // mot de passe, jamais connecté à l'application), n'est même pas relu chez Keycloak : la nuit ne relit que les candidats.
    [Fact]
    public async Task NightPassDeletesOnlySignupsAbandonedForSevenDays()
    {
        using var api = new ApiWithoutNightTask();
        var client = api.CreateClient();
        var now = DateTime.UtcNow;
        var lifetime = KeycloakReconciliationService.AbandonedSignupLifetime;
        var abandoned = AddAbandonedSignup(api, now - lifetime - TimeSpan.FromMinutes(1));
        var tooRecent = AddAbandonedSignup(api, now - lifetime + TimeSpan.FromHours(1));
        var withPassword = AddAbandonedSignup(api, now - lifetime - TimeSpan.FromDays(1));
        api.Keycloak.Get(withPassword)!.HasCredentials = true;
        var unconfirmed = AddAbandonedSignup(api, now - lifetime - TimeSpan.FromDays(1));
        api.Keycloak.Get(unconfirmed)!.IsEmailConfirmed = false;
        var profileSubject = Guid.NewGuid();
        var profileEmail = CreateUniqueEmail("nuit-abandon-profil");
        var normal = Guid.NewGuid();
        api.Keycloak.Add(normal, CreateUniqueEmail("nuit-normal"), createdAt: now.AddDays(-30));

        try
        {
            Assert.Equal(HttpStatusCode.OK, (await CreateProfileAsync(api, client, KeycloakTestTokens.Create(profileSubject, profileEmail))).StatusCode);
            var withProfile = api.Keycloak.Get(profileSubject)!;
            withProfile.IsAwaitingPassword = true;
            withProfile.HasCredentials = false;

            var result = await ReconcileAsync(api);

            Assert.Equal(1, result.DeletedSignups);
            Assert.Equal([abandoned], api.Keycloak.Deleted.ToList());
            Assert.All([tooRecent, withPassword, unconfirmed, profileSubject, normal], subject => Assert.NotNull(api.Keycloak.Get(subject)));
            Assert.DoesNotContain(tooRecent, api.Keycloak.Reads);
            Assert.DoesNotContain(normal, api.Keycloak.Reads);
            Assert.Equal(0, (await ReconcileAsync(api)).DeletedSignups);
        }
        finally
        {
            await DeleteAccountAsync(profileEmail);
        }
    }

    // Un profil d'au moins un jour dont le compte Keycloak n'existe plus est effacé, avec l'e-mail qui le dit ; un profil plus
    // récent reste, comme un profil que la liste a sauté mais que Keycloak connaît encore quand on le relit.
    [Fact]
    public async Task NightPassErasesProfilesWhoseKeycloakAccountIsGone()
    {
        using var api = new ApiWithoutNightTask();
        var now = DateTime.UtcNow;
        var listed = await AddProfileAsync(api, "nuit-present", now.AddDays(-2), keepAtKeycloak: true);
        var orphan = await AddProfileAsync(api, "nuit-orphelin", now.AddDays(-2), keepAtKeycloak: false);
        var recent = await AddProfileAsync(api, "nuit-recent", now.AddHours(-23), keepAtKeycloak: false);
        var skipped = await AddProfileAsync(api, "nuit-saute", now.AddDays(-2), keepAtKeycloak: true);
        api.Keycloak.HiddenFromList[skipped.Subject] = true;

        try
        {
            var result = await ReconcileAsync(api);

            Assert.Equal((1, 0), (result.ErasedProfiles, result.OrphansLeft));
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            Assert.False(await databaseContext.Users.AnyAsync(row => row.KeycloakSubject == orphan.Subject));
            Assert.Equal(3, await databaseContext.Users.CountAsync(row =>
                row.KeycloakSubject == listed.Subject || row.KeycloakSubject == recent.Subject || row.KeycloakSubject == skipped.Subject));
            Assert.Contains(orphan.Subject, api.Keycloak.Reads);
            await WaitUntilAsync(() => api.EmailSender.FindSentEmailsTo(orphan.Email, ErasedSubject).Count == 1);
        }
        finally
        {
            await DeleteAccountsAsync(listed, orphan, recent, skipped);
        }
    }

    // Plus de 10 profils absents de Keycloak en une nuit : aucun n'est effacé, et le résultat le dit. Une liste vide n'efface rien
    // non plus : c'est plus sûrement un Keycloak mal réglé qu'une vague d'effacements.
    [Fact]
    public async Task NightPassErasesNothingWhenKeycloakLooksWrong()
    {
        using var api = new ApiWithoutNightTask();
        var now = DateTime.UtcNow;
        var orphans = new List<TestProfile>();
        for (var number = 0; number <= KeycloakReconciliationService.MaximumOrphansPerPass; number++)
        {
            orphans.Add(await AddProfileAsync(api, "nuit-trop", now.AddDays(-2), keepAtKeycloak: false));
        }

        try
        {
            var withEmptyList = await ReconcileAsync(api);
            Assert.Equal((0, 0), (withEmptyList.ErasedProfiles, withEmptyList.OrphansLeft));

            var listed = await AddProfileAsync(api, "nuit-trop-present", now.AddDays(-2), keepAtKeycloak: true);
            orphans.Add(listed);
            var result = await ReconcileAsync(api);

            Assert.Equal((0, KeycloakReconciliationService.MaximumOrphansPerPass + 1), (result.ErasedProfiles, result.OrphansLeft));
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            var subjects = orphans.Select(profile => profile.Subject).ToList();
            Assert.Equal(orphans.Count, await databaseContext.Users.CountAsync(row => subjects.Contains(row.KeycloakSubject)));
        }
        finally
        {
            await DeleteAccountsAsync(orphans.ToArray());
        }
    }

    // Une adresse confirmée chez Keycloak que les règles de l'API refusent laisse l'ancienne copie, et le résultat donne le compte.
    [Fact]
    public async Task NightPassReportsAddressesTheApiRefuses()
    {
        using var api = new ApiWithoutNightTask();
        var profile = await AddProfileAsync(api, "nuit-refusee", DateTime.UtcNow, keepAtKeycloak: true);
        api.Keycloak.Get(profile.Subject)!.Email = "pas une adresse";

        try
        {
            var result = await ReconcileAsync(api);

            Assert.Equal([profile.Subject], result.RefusedEmails);
            Assert.Equal(0, result.CopiedEmails);
            await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
            Assert.Equal(profile.Email, (await databaseContext.Users.SingleAsync(row => row.KeycloakSubject == profile.Subject)).Email);
        }
        finally
        {
            await DeleteAccountsAsync(profile);
        }
    }

    // Ajoute au faux Keycloak une inscription confirmée, sans aucun moyen de connexion, qui attend son mot de passe depuis ce
    // moment, et rend son identifiant.
    private static Guid AddAbandonedSignup(ApiWithoutNightTask api, DateTime createdAt)
    {
        var subject = Guid.NewGuid();
        var account = api.Keycloak.Add(subject, CreateUniqueEmail("nuit-abandon"), createdAt: createdAt);
        account.IsAwaitingPassword = true;
        account.HasCredentials = false;
        account.PasswordSetAt = null;

        return subject;
    }

    // Crée en base un profil Keycloak dont les CGU sont acceptées à ce moment ; garde son compte au faux Keycloak, ou non.
    private static async Task<TestProfile> AddProfileAsync(ApiWithoutNightTask api, string label, DateTime acceptedAt, bool keepAtKeycloak)
    {
        var profile = new TestProfile(Guid.NewGuid(), CreateUniqueEmail(label));
        await using var databaseContext = LocalTestDatabase.CreateDatabaseContext();
        await databaseContext.Database.ExecuteSqlAsync($"""
            INSERT INTO utilisateur (email_utilisateur, sujet_keycloak, version_cgu_acceptee, date_acceptation_cgu)
            VALUES ({profile.Email}, {profile.Subject}, 'essai', {acceptedAt})
            """);
        if (keepAtKeycloak)
        {
            api.Keycloak.Add(profile.Subject, profile.Email);
        }

        return profile;
    }

    // Efface ces profils, et les e-mails qui attendent encore pour eux.
    private static async Task DeleteAccountsAsync(params TestProfile[] profiles)
    {
        foreach (var profile in profiles)
        {
            await DeleteAccountAsync(profile.Email);
            await DeleteQueuedEmailsToAsync(profile.Email);
        }
    }

    // Lance un passage de la tâche de nuit avec Keycloak, dans sa propre portée.
    private static async Task<KeycloakReconciliationResult> ReconcileAsync(ApiWithoutNightTask api)
    {
        using var scope = api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<KeycloakReconciliationService>().ReconcileAsync();
    }

    // Un profil créé par un test : son compte Keycloak et son adresse.
    private sealed record TestProfile(Guid Subject, string Email);

    // L'API sans sa tâche de nuit ni le nettoyage horaire des inscriptions non confirmées : tous deux feraient un passage au
    // démarrage, pendant que le test prépare ses comptes, et effaceraient chez Keycloak ce que le test regarde. Les tests lancent
    // eux-mêmes chaque passage de nuit.
    private sealed class ApiWithoutNightTask : ApiFactoryWithKeycloakTokens
    {
        // Retire les deux tâches du branchement de l'API (nom imposé par le framework).
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.Remove(services.Single(service => service.ImplementationType == typeof(KeycloakReconciliationBackgroundService)));
                services.Remove(services.Single(service => service.ImplementationType == typeof(UnconfirmedAccountsCleanupBackgroundService)));
            });
        }
    }
}
