using System.Globalization;

namespace WalletFlow.Api.Configuration;

// La sonde de santé de l'image Docker : « dotnet WalletFlow.Api.dll --sonde-sante » interroge le point de santé « live » de
// l'API qui tourne dans le même conteneur, sur le port des points de santé, et sort avec 0 si elle répond, 1 sinon. L'image
// n'a ni curl ni wget : la sonde n'ajoute aucun outil. Elle envoie le premier nom de « AllowedHosts », que le filtre des noms
// accepte.
public static class HealthProbe
{
    public const string Argument = "--sonde-sante";

    // Le temps laissé à l'API pour répondre, avant de la dire malade.
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    // Interroge le point de santé, et renvoie le code de sortie du processus. Sans port des points de santé, la sonde ne peut
    // rien interroger : elle échoue.
    public static async Task<int> RunAsync(IConfiguration configuration)
    {
        var healthPort = HealthConfiguration.ReadHealthPort(configuration);

        if (healthPort == null)
        {
            await Console.Error.WriteLineAsync("Le réglage « " + HealthConfiguration.HealthPortSetting + " » manque : la sonde ne sait pas où frapper.");
            return 1;
        }

        var host = (configuration["AllowedHosts"] ?? "localhost").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "localhost";
        using var client = new HttpClient { Timeout = Timeout };
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "http://127.0.0.1:" + healthPort.Value.ToString(CultureInfo.InvariantCulture) + HealthConfiguration.LivePath);
        request.Headers.Host = host;

        try
        {
            using var response = await client.SendAsync(request);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
