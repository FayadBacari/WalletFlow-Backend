using System.Net.Http.Headers;
using WalletFlow.Api.Authentication;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;
using WalletFlow.Tests.EndToEnd;
using WalletFlow.Tests.Fakes;
using static WalletFlow.Tests.Api.ApiTestValues;

namespace WalletFlow.Tests.Api;

// Connecte un compte comme l'application mobile, par un jeton de Keycloak (étape B5) : un profil relié à Keycloak dans la fausse
// base, son compte dans le faux Keycloak, son installation déjà enregistrée, et un client qui envoie le jeton et l'installation à
// chaque requête. Le jeton naît d'une connexion d'il y a 10 secondes, sur l'horloge de la fabrique.
public static class KeycloakTokenLogin
{
    // Un compte connecté par jeton : son client et son profil.
    public sealed record TokenUser(HttpClient Client, User Account, Guid Subject, Guid Installation);

    // Ajoute le profil et le connecte. role donne le rôle en base ; withKeycloakTwoFactor active la double authentification chez
    // Keycloak, que l'administration exige.
    public static TokenUser LogInWithToken(
        ApiFactoryWithFakes api,
        string email = Email,
        UserRole role = UserRole.User,
        bool withKeycloakTwoFactor = false)
    {
        var (account, subject, installation) = AddTokenAccount(api, email, role, withKeycloakTwoFactor);

        return new TokenUser(CreateTokenClient(api, subject, email, installation), account, subject, installation);
    }

    // Ajoute le profil, son compte dans le faux Keycloak et son installation enregistrée, sans créer de client : un test qui parle
    // au vrai serveur Kestrel crée le sien, puis lui donne le jeton avec SendTokenFrom.
    public static (User Account, Guid Subject, Guid Installation) AddTokenAccount(
        ApiFactoryWithFakes api,
        string email = Email,
        UserRole role = UserRole.User,
        bool withKeycloakTwoFactor = false)
    {
        var subject = Guid.NewGuid();
        var account = new User(subject, email, new TermsAcceptance(TermsOfUse.CurrentVersion, api.Clock.GetUtcNow().UtcDateTime));
        if (role != UserRole.User)
        {
            EntityValues.WriteProperty(account, nameof(User.Role), role);
        }

        api.AccountRepository.SavedUsers.Add(account);
        api.Keycloak.Add(subject, email).IsTwoFactorEnabled = withKeycloakTwoFactor;
        var installation = Guid.NewGuid();
        api.DeviceRepository.SavedDevices.Add(new Device(InstallationFingerprint.Of(account.Id, installation), account.Id, api.Clock.GetUtcNow().UtcDateTime));

        return (account, subject, installation);
    }

    // Enregistre une autre installation du même compte, comme un second téléphone, et rend son client.
    public static HttpClient LogInOnAnotherDevice(ApiFactoryWithFakes api, TokenUser user)
    {
        var installation = Guid.NewGuid();
        api.DeviceRepository.SavedDevices.Add(new Device(InstallationFingerprint.Of(user.Account.Id, installation), user.Account.Id, api.Clock.GetUtcNow().UtcDateTime));

        return CreateTokenClient(api, user.Subject, user.Account.Email, installation);
    }

    // Crée un client qui envoie le jeton de ce compte et cette installation à chaque requête.
    public static HttpClient CreateTokenClient(ApiFactoryWithFakes api, Guid subject, string email, Guid installation)
    {
        var client = api.CreateClient();
        SendTokenFrom(client, api, subject, email, installation);

        return client;
    }

    // Fait envoyer à ce client le jeton de ce compte, né d'une connexion d'il y a 10 secondes, et cette installation, à chaque
    // requête.
    public static void SendTokenFrom(HttpClient client, ApiFactoryWithFakes api, Guid subject, string email, Guid installation)
    {
        var token = KeycloakTestTokens.Create(subject, email, claims =>
            claims["auth_time"] = KeycloakTestTokens.ToSeconds(api.Clock.GetUtcNow().AddSeconds(-10)));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add(WalletFlowAuthentication.InstallationHeader, installation.ToString());
    }
}
