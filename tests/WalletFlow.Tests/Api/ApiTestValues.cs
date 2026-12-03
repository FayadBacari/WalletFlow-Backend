using System.Net;
using System.Text.Json;

namespace WalletFlow.Tests.Api;

// Valeurs et aides communes aux tests de l'API : l'adresse du compte de test, la lecture des erreurs et des liens, et l'attente
// des e-mails préparés en arrière-plan.
public static class ApiTestValues
{
    public const string Email = "utilisateur@exemple.test";
    public const string WrongPassword = "Mauvais-Mot-De-Passe-2";

    // Vérifie qu'une erreur a le format commun, avec exactement ce titre en français.
    public static async Task AssertProblemTitleAsync(HttpResponseMessage response, HttpStatusCode statusCode, string title)
    {
        Assert.Equal(statusCode, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var jsonDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(title, jsonDocument.RootElement.GetProperty("title").GetString());
    }

    // Retrouve le jeton écrit après « #token= » dans le lien d'un e-mail.
    public static string ReadLinkToken(string body)
    {
        var textAfterMarker = body.Split("#token=")[1];

        return textAfterMarker.Split('\n')[0].Trim();
    }

    // Lit le premier message d'erreur d'un champ dans la réponse.
    public static async Task<string?> ReadFieldErrorAsync(HttpResponseMessage response, string fieldName)
    {
        var jsonDocument = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return jsonDocument.RootElement.GetProperty("errors").GetProperty(fieldName)[0].GetString();
    }

    // Attend qu'une condition devienne vraie : les e-mails sont préparés en arrière-plan, après la réponse de la route.
    public static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var checkNumber = 1; checkNumber <= 200; checkNumber++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(25));
        }

        Assert.True(condition(), "La condition attendue n'est jamais devenue vraie.");
    }
}
