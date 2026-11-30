using WalletFlow.Api.Contracts;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WalletFlow.Api.Controllers;
using WalletFlow.Api.Configuration;
using WalletFlow.Application.UserAccounts;
using WalletFlow.Domain.UsersAndSecurity;
using static WalletFlow.Tests.Api.RegistrationRequestTestValues;

namespace WalletFlow.Tests.Api;

// Vérifie la route d'inscription de bout en bout : validation, réponse, limite de débit, en-têtes.
public class AccountRegistrationEndpointTests
{
    // Crée un client dont les requêtes viennent de cette adresse IP.
    private static HttpClient CreateClientFromIp(ApiFactoryWithFakes api, string ipAddress)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add(VisitorAddressStartupFilter.VisitorAddressHeader, ipAddress);

        return client;
    }

    // La réponse est la même dans les trois états de l'adresse : seul l'e-mail change (SS §2).
    [Fact]
    public async Task AnswerIsIdenticalWhetherTheAddressIsFreeUnconfirmedOrConfirmed()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();
        var request = new { email = "visiteur@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true };

        // Chaque e-mail part par la file avant l'inscription suivante : sinon, le nouveau lien remplacerait celui qui attend.
        var freeAddressResponse = await client.PostAsJsonAsync(RegistrationEndpoint, request);
        await RecoveryRequestTestValues.WaitUntilAsync(() => api.EmailSender.SentEmails.Count == 1);
        var unconfirmedResponse = await client.PostAsJsonAsync(RegistrationEndpoint, request);
        await RecoveryRequestTestValues.WaitUntilAsync(() => api.EmailSender.SentEmails.Count == 2);
        api.AccountRepository.SavedUsers[0].ConfirmEmail();
        var confirmedResponse = await client.PostAsJsonAsync(RegistrationEndpoint, request);
        await RecoveryRequestTestValues.WaitUntilAsync(() => api.EmailSender.SentEmails.Count == 3);

        Assert.Equal(HttpStatusCode.OK, freeAddressResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, unconfirmedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, confirmedResponse.StatusCode);
        var responseText = await freeAddressResponse.Content.ReadAsStringAsync();
        Assert.Equal(responseText, await unconfirmedResponse.Content.ReadAsStringAsync());
        Assert.Equal(responseText, await confirmedResponse.Content.ReadAsStringAsync());

        // Seul l'e-mail change : un lien de confirmation, un nouveau lien, puis un simple avertissement.
        Assert.Single(api.AccountRepository.SavedUsers);
        var emails = api.EmailSender.SentEmails;
        Assert.Equal(3, emails.Count);
        Assert.Contains("confirm-email#token=", emails[0].Body);
        Assert.Contains("confirm-email#token=", emails[1].Body);
        Assert.DoesNotContain("confirm-email", emails[2].Body);
    }

    // SS §6 : 3 inscriptions par heure pour une même adresse e-mail, même depuis plusieurs adresses IP.
    [Fact]
    public async Task FourthRegistrationOfTheSameAddressIsRefusedEvenFromAnotherIpAddress()
    {
        using var api = new ApiFactoryWithFakes();
        var request = new { email = "victime@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true };

        for (var registrationNumber = 1; registrationNumber <= 3; registrationNumber++)
        {
            var allowedClient = CreateClientFromIp(api, "203.0.113." + registrationNumber);
            var allowedResponse = await allowedClient.PostAsJsonAsync(RegistrationEndpoint, request);
            Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);

            // Chaque lien part par la file avant l'inscription suivante : sinon, le nouveau lien remplacerait celui qui attend.
            var sentCount = registrationNumber;
            await RecoveryRequestTestValues.WaitUntilAsync(() =>
                api.EmailSender.SentEmails.Count == sentCount && api.EmailRequests.ReadSavedRequests().Count == 0);
        }

        var fourthClient = CreateClientFromIp(api, "203.0.113.4");
        var fourthResponse = await fourthClient.PostAsJsonAsync(RegistrationEndpoint, request);

        Assert.Equal(HttpStatusCode.TooManyRequests, fourthResponse.StatusCode);
        await TooManyRequestsAssertions.AssertTooManyRequestsAsync(fourthResponse, 3600);

        // La quatrième n'a rien mis dans la file : aucun e-mail ne partira plus tard.
        Assert.Empty(api.EmailRequests.ReadSavedRequests());
        Assert.Equal(3, api.EmailSender.SentEmails.Count);
        SecurityHeadersAssertions.AssertExactSecurityHeaders(fourthResponse);

        // Une heure plus tard, l'adresse est de nouveau acceptée.
        api.Clock.Advance(TimeSpan.FromHours(1));
        var laterClient = CreateClientFromIp(api, "203.0.113.5");
        var laterResponse = await laterClient.PostAsJsonAsync(RegistrationEndpoint, request);
        Assert.Equal(HttpStatusCode.OK, laterResponse.StatusCode);
    }

    // L'inscription n'attend pas le serveur d'e-mails : en panne, elle est acceptée, et son lien part dès qu'il revient, par la
    // file qui le réessaie (SS §9).
    [Fact]
    public async Task EmailServerDownStillAcceptsTheRegistrationAndTheLinkLeavesLater()
    {
        using var productionApi = new ApiFactoryInProduction();
        var client = productionApi.CreateClient();
        var request = new { email = "visiteur@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true };
        productionApi.EmailSender.AlwaysFails = true;

        var response = await client.PostAsJsonAsync(RegistrationEndpoint, request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await RecoveryRequestTestValues.WaitUntilAsync(() =>
            productionApi.EmailRequests.ReadSavedRequests().Any(queued => queued.FailedTryCount > 0));
        Assert.Empty(productionApi.EmailSender.SentEmails);

        productionApi.EmailSender.AlwaysFails = false;
        productionApi.Clock.Advance(TimeSpan.FromHours(1));
        productionApi.EmailRequests.WakeUp.Signal();
        await RecoveryRequestTestValues.WaitUntilAsync(() => productionApi.EmailSender.SentEmails.Count == 1);

        Assert.Contains("confirm-email#token=", Assert.Single(productionApi.EmailSender.SentEmails).Body);
    }

    // SS §7 : même au niveau le plus détaillé, le journal ne contient ni adresse, ni mot de passe, ni jeton.
    [Fact]
    public async Task TechnicalLogNeverContainsAddressPasswordOrToken()
    {
        using var api = new ApiFactoryLoggingEverything();
        var client = api.CreateClient();
        var request = new { email = "visiteur-du-journal@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true };

        await client.PostAsJsonAsync(RegistrationEndpoint, request);
        await RecoveryRequestTestValues.WaitUntilAsync(() => api.EmailSender.SentEmails.Count == 1);
        var confirmationToken = ReadConfirmationToken(api.EmailSender.SentEmails[0].Body);
        await client.PostAsJsonAsync(ConfirmationEndpoint, new { token = confirmationToken, password = "Autre-Mot-De-Passe-2" });
        await client.PostAsJsonAsync(ConfirmationEndpoint, new { token = confirmationToken, password = ValidPassword });
        api.EmailSender.AlwaysFails = true;
        await client.PostAsJsonAsync(RegistrationEndpoint, request);

        var messages = api.LoggerProvider.Messages;
        Assert.Contains(messages, message => message.StartsWith("Debug", StringComparison.Ordinal));

        var logText = string.Join("\n", messages);
        Assert.DoesNotContain("visiteur-du-journal@exemple.test", logText);
        Assert.DoesNotContain(ValidPassword, logText);
        Assert.DoesNotContain("Autre-Mot-De-Passe-2", logText);
        Assert.DoesNotContain(confirmationToken, logText);
    }

    [Fact]
    public async Task PasswordBreakingTheRulesIsRefusedWithTheRuleToRespect()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "visiteur@exemple.test", password = "trop-court", acceptsTerms = true, confirmsAdult = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var jsonDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = jsonDocument.RootElement.GetProperty("errors");
        Assert.Equal(ErrorMessages.PasswordBreaksRules, errors.GetProperty("password")[0].GetString());
        Assert.Empty(api.AccountRepository.SavedUsers);
        Assert.Empty(api.EmailSender.SentEmails);
    }

    // SS §2 : un mot de passe des fuites connues est refusé sur son champ, sans rien écrire ni envoyer.
    [Fact]
    public async Task BreachedPasswordIsRefusedOnItsField()
    {
        using var api = new ApiFactoryWithFakes();
        api.BreachedPasswordChecker.AddBreachedPassword(ValidPassword);
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "visiteur@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors");
        Assert.Equal(ErrorMessages.BreachedPassword, errors.GetProperty("password")[0].GetString());
        Assert.Empty(api.AccountRepository.SavedUsers);
        Assert.Empty(api.EmailSender.SentEmails);
    }

    // Un champ absent, null ou vide reçoit un message clair en français, jamais une erreur 500.
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"email\":null,\"password\":null}")]
    [InlineData("{\"email\":\"\",\"password\":\"\"}")]
    [InlineData("{\"email\":\"   \",\"password\":\"   \"}")]
    public async Task RequestWithoutEmailAndPasswordIsRefusedWithBothErrors(string requestBody)
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        var response = await client.PostAsync(
            RegistrationEndpoint,
            new StringContent(requestBody, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var jsonDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = jsonDocument.RootElement.GetProperty("errors");
        Assert.Equal("L'adresse e-mail est obligatoire.", errors.GetProperty("email")[0].GetString());
        Assert.Equal("Le mot de passe est obligatoire.", errors.GetProperty("password")[0].GetString());
    }

    // SS §4 : seuls les champs prévus sont lus. Ajouter un champ à la requête ne donne aucun droit.
    [Fact]
    public async Task ExtraFieldsSentByTheVisitorCannotChooseRoleOrConfirmation()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            RegistrationEndpoint,
            new
            {
                email = "visiteur@exemple.test",
                password = ValidPassword,
                acceptsTerms = true,
                confirmsAdult = true,
                role = "Administrator",
                isEmailConfirmed = true
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var user = Assert.Single(api.AccountRepository.SavedUsers);
        Assert.Equal(UserRole.User, user.Role);
        Assert.False(user.IsEmailConfirmed);
    }

    // SS §6 : 5 inscriptions par heure et par adresse IP, puis « trop de requêtes » (429).
    [Fact]
    public async Task SixthRegistrationFromTheSameAddressIsRefusedWithTooManyRequests()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        for (var registrationNumber = 1; registrationNumber <= 5; registrationNumber++)
        {
            var allowedResponse = await client.PostAsJsonAsync(
                RegistrationEndpoint,
                new { email = "visiteur" + registrationNumber + "@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });
            Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        }

        var sixthResponse = await client.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "visiteur6@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });

        Assert.Equal(HttpStatusCode.TooManyRequests, sixthResponse.StatusCode);
        Assert.Equal(5, api.AccountRepository.SavedUsers.Count);
        SecurityHeadersAssertions.AssertExactSecurityHeaders(sixthResponse);
    }

    // SS §6 : la limite compte les requêtes de chaque adresse IP séparément.
    [Fact]
    public async Task VisitorFromAnotherAddressIsNotBlockedByTheLimitOfTheFirstOne()
    {
        using var api = new ApiFactoryWithFakes();
        var firstClient = CreateClientFromIp(api, "203.0.113.1");
        var secondClient = CreateClientFromIp(api, "203.0.113.2");

        for (var registrationNumber = 1; registrationNumber <= 5; registrationNumber++)
        {
            await firstClient.PostAsJsonAsync(
                RegistrationEndpoint,
                new { email = "visiteur" + registrationNumber + "@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });
        }

        var sixthResponse = await firstClient.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "visiteur6@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });
        var firstResponse = await secondClient.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "visiteur7@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });

        Assert.Equal(HttpStatusCode.TooManyRequests, sixthResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
    }

    // SS §6 : fige la limite écrite dans la stratégie. Le test ne peut pas attendre une heure pour la vérifier.
    [Fact]
    public void SignupLimitFollowsTheValuesOfTheSecurityStrategy()
    {
        var signupLimit = RateLimitingConfiguration.SignupLimit;

        Assert.Equal(5, signupLimit.Maximum);
        Assert.Equal(TimeSpan.FromHours(1), signupLimit.Window);
    }

    // La description de l'API est publiée en développement (voir le test du mode production).
    [Fact]
    public async Task OpenApiDescriptionIsPublishedInDevelopment()
    {
        using var api = new ApiFactoryInDevelopment();
        var client = api.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // SS §6 : chaque réponse porte les en-têtes de sécurité, avec les valeurs exactes de la stratégie.
    [Fact]
    public async Task RegistrationAnswerCarriesTheFourSecurityHeaders()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "visiteur@exemple.test", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        SecurityHeadersAssertions.AssertExactSecurityHeaders(response);
    }

    // SS §6 : une requête refusée reçoit les mêmes en-têtes de sécurité.
    [Fact]
    public async Task RefusedRegistrationAnswerAlsoCarriesTheFourSecurityHeaders()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "visiteur@exemple.test", password = "trop-court", acceptsTerms = true, confirmsAdult = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        SecurityHeadersAssertions.AssertExactSecurityHeaders(response);
    }

    // Le caractère NUL, que PostgreSQL ne sait pas enregistrer, est écarté avant d'arriver à la base.
    [Fact]
    public async Task EmailAddressContainingNullCharacterIsRefusedBeforeReachingTheDatabase()
    {
        using var api = new ApiFactoryWithFakes();
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            RegistrationEndpoint,
            new { email = "\"a\\\u0000\"@exemple.fr", password = ValidPassword, acceptsTerms = true, confirmsAdult = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var jsonDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = jsonDocument.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("email", out _));
        Assert.Empty(api.AccountRepository.SavedUsers);
        Assert.Empty(api.EmailSender.SentEmails);
    }
}
