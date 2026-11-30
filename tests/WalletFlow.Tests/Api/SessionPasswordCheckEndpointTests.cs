using System.Net;
using static WalletFlow.Tests.Api.LoginRequestTestValues;
using static WalletFlow.Tests.Api.RegistrationRequestTestValues;
using static WalletFlow.Tests.Api.TwoFactorRequestTestValues;

namespace WalletFlow.Tests.Api;

// Vérifie dans la vraie API, avec une fausse base, que chaque action sensible répond « trop de requêtes » (429) quand le compte
// a fait ses vérifications du mot de passe de l'heure (SS §6), avec le délai de la fenêtre, au lieu de dire que le mot de passe
// est faux.
public class SessionPasswordCheckEndpointTests
{
    [Theory]
    [InlineData("/api/account/password", "password")]
    [InlineData("/api/account/email", "email")]
    [InlineData("/api/account/export", "export")]
    [InlineData("/api/account/delete", "delete")]
    [InlineData("/api/account/two-factor/start-activation", "start-activation")]
    public async Task SensitiveActionAnswersTooManyRequestsOnceTheChecksAreUsedUp(string endpoint, string action)
    {
        using var api = new ApiFactoryWithFakes();
        await AddAccountAsync(api);
        var client = CreateBrowserClient(api);
        var csrfToken = await LogInThenGetCsrfTokenAsync(client);
        api.AttemptCounter.RefusesEveryAttempt = true;
        object body = action switch
        {
            "password" => new { currentPassword = ValidPassword, newPassword = "Nouveau-Mot-De-Passe-1" },
            "email" => new { password = ValidPassword, newEmail = "nouvelle@exemple.test" },
            _ => new { password = ValidPassword }
        };

        var response = await SendSettingsRequestAsync(client, endpoint, body, csrfToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("3600", Assert.Single(response.Headers.GetValues("Retry-After")));
    }

    // La désactivation de la double authentification aussi, avant même le code.
    [Fact]
    public async Task TwoFactorDeactivationAnswersTooManyRequestsOnceTheChecksAreUsedUp()
    {
        using var api = new ApiFactoryWithFakes();
        var activated = await AddActivatedAccountAsync(api);
        var client = CreateBrowserClient(api);
        var csrfToken = await LogInWithCodeThenGetCsrfTokenAsync(api, client, activated.Secret);
        WaitForNextCode(api);
        api.AttemptCounter.RefusesEveryAttempt = true;

        var response = await SendSettingsRequestAsync(
            client,
            "/api/account/two-factor/deactivate",
            new { password = ValidPassword, code = CalculateCurrentCode(api, activated.Secret) },
            csrfToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.True(activated.UserAccount.IsTwoFactorEnabled);
    }
}
