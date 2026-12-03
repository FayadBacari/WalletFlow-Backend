using WalletFlow.Application.KeycloakProfiles;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Tests.Fakes;

namespace WalletFlow.Tests.Application;

// Vérifie l'effacement chez Keycloak des inscriptions non confirmées (GR Auth), avec un faux Keycloak.
public class UnconfirmedAccountsCleanupServiceTests
{
    // Chez Keycloak, seule une inscription non confirmée de plus de 25 heures est effacée. Restent :
    // - une inscription dont le lien de 24 heures vient d'expirer, gardée une heure de plus ;
    // - une adresse confirmée.
    // Une panne de Keycloak remonte, sans rien effacer.
    [Fact]
    public async Task OnlyOldUnconfirmedKeycloakSignupsAreErased()
    {
        var clock = new FakeTimeProvider();
        var now = clock.GetUtcNow().UtcDateTime;
        var keycloak = new FakeKeycloakAccounts();
        var old = keycloak.Add(Guid.NewGuid(), "ancienne@exemple.test", isEmailConfirmed: false, createdAt: now.AddHours(-26)).Subject;
        var recent = keycloak.Add(Guid.NewGuid(), "recente@exemple.test", isEmailConfirmed: false, createdAt: now.AddHours(-24).AddMinutes(-30)).Subject;
        var confirmed = keycloak.Add(Guid.NewGuid(), "confirmee@exemple.test", createdAt: now.AddHours(-48)).Subject;
        var service = new UnconfirmedAccountsCleanupService(keycloak, clock);

        Assert.Equal(1, await service.DeleteExpiredKeycloakSignupsAsync());

        Assert.Equal([old], keycloak.Deleted);
        Assert.NotNull(keycloak.Get(recent));
        Assert.NotNull(keycloak.Get(confirmed));
        keycloak.IsDown = true;
        await Assert.ThrowsAsync<KeycloakUnavailableException>(() => service.DeleteExpiredKeycloakSignupsAsync());
    }

    // Chaque compte de la liste est relu juste avant son effacement. Restent, même si la liste les donne :
    // - une adresse confirmée depuis la lecture de la liste ;
    // - une inscription trop récente ;
    // - un compte déjà effacé ailleurs.
    [Fact]
    public async Task EachKeycloakSignupIsReadAgainBeforeItsErasure()
    {
        var clock = new FakeTimeProvider();
        var now = clock.GetUtcNow().UtcDateTime;
        var keycloak = new FakeKeycloakAccounts();
        var confirmedSince = keycloak.Add(Guid.NewGuid(), "confirmee-depuis@exemple.test", createdAt: now.AddHours(-48)).Subject;
        var recent = keycloak.Add(Guid.NewGuid(), "recente@exemple.test", isEmailConfirmed: false, createdAt: now.AddHours(-1)).Subject;
        keycloak.ListedAsUnconfirmed.Enqueue(confirmedSince);
        keycloak.ListedAsUnconfirmed.Enqueue(recent);
        keycloak.ListedAsUnconfirmed.Enqueue(Guid.NewGuid());
        var service = new UnconfirmedAccountsCleanupService(keycloak, clock);

        Assert.Equal(0, await service.DeleteExpiredKeycloakSignupsAsync());

        Assert.Empty(keycloak.Deleted);
        Assert.NotNull(keycloak.Get(confirmedSince));
        Assert.NotNull(keycloak.Get(recent));
    }

    // Un passage efface 500 inscriptions Keycloak au plus : le suivant reprend la suite.
    [Fact]
    public async Task APassErasesAtMost500KeycloakSignups()
    {
        var clock = new FakeTimeProvider();
        var now = clock.GetUtcNow().UtcDateTime;
        var keycloak = new FakeKeycloakAccounts();
        for (var signup = 0; signup < 501; signup++)
        {
            keycloak.Add(Guid.NewGuid(), "inscription-" + signup + "@exemple.test", isEmailConfirmed: false, createdAt: now.AddHours(-30));
        }

        var service = new UnconfirmedAccountsCleanupService(keycloak, clock);

        Assert.Equal(500, await service.DeleteExpiredKeycloakSignupsAsync());
        Assert.Equal(1, await service.DeleteExpiredKeycloakSignupsAsync());
        Assert.Equal(0, await service.DeleteExpiredKeycloakSignupsAsync());
    }
}
