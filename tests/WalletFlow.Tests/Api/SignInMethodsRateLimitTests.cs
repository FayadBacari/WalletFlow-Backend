using System.Net;
using WalletFlow.Api.Configuration;
using static WalletFlow.Tests.Api.KeycloakTokenLogin;
using static WalletFlow.Tests.Api.TooManyRequestsAssertions;

namespace WalletFlow.Tests.Api;

// Vérifie la limite des moyens de connexion (SS §6) : la désactivation de la double authentification et le retrait d'une passkey,
// 10 par heure et par adresse IP, les deux routes ensemble. Chaque demande compte, qu'elle réussisse ou non.
public class SignInMethodsRateLimitTests
{
    private const string TwoFactorEndpoint = "/api/account/two-factor";
    private const string PasskeysEndpoint = "/api/account/passkeys";

    // Dix demandes sur une route, chacune d'un autre compte, font refuser la onzième sur l'autre route : les deux déclarent la
    // limite, et la partagent. La liste des passkeys, elle, n'est pas limitée.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EleventhChangeFromTheSameAddressIsRefusedOnBothRoutes(bool passkeysFirst)
    {
        using var api = new ApiFactoryWithFakes();
        for (var requestNumber = 1; requestNumber <= RateLimitingConfiguration.SignInMethodsLimit.Maximum; requestNumber++)
        {
            var user = LogInWithToken(api, "compte-" + requestNumber + "@exemple.test");
            var response = await user.Client.DeleteAsync(passkeysFirst ? PasskeysEndpoint + "/" + Guid.NewGuid() : TwoFactorEndpoint);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, response.StatusCode);
        }

        var last = LogInWithToken(api, "compte-11@exemple.test");
        var eleventh = await last.Client.DeleteAsync(passkeysFirst ? TwoFactorEndpoint : PasskeysEndpoint + "/" + Guid.NewGuid());

        Assert.Equal(HttpStatusCode.TooManyRequests, eleventh.StatusCode);
        await AssertTooManyRequestsWithinAsync(eleventh, RateLimitingConfiguration.SignInMethodsLimit.Window);
        Assert.Equal(HttpStatusCode.OK, (await last.Client.GetAsync(PasskeysEndpoint)).StatusCode);
    }
}
