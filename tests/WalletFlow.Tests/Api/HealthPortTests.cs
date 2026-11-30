using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using WalletFlow.Api.Configuration;

namespace WalletFlow.Tests.Api;

// Vérifie le port des points de santé (SS §11) : avec le réglage « HealthPort », les points de santé ne répondent que sur ce port,
// et ce port ne sert rien d'autre. Vérifie aussi la sonde de l'image Docker.
public class HealthPortTests
{
    private const int HealthPort = 8081;
    private const int ApiPort = 8080;

    // Envoie une requête en HTTPS, comme si elle arrivait sur ce port de la machine.
    private static async Task<HttpResponseMessage> GetOnPortAsync(HttpClient client, string path, int port)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(VisitorAddressStartupFilter.LocalPortHeader, port.ToString(System.Globalization.CultureInfo.InvariantCulture));

        return await client.SendAsync(request);
    }

    // Sur le port des points de santé, seuls eux répondent ; sur le port de l'API, ils n'existent pas.
    [Fact]
    public async Task HealthEndpointsAnswerOnlyOnTheirPortAndNothingElseDoes()
    {
        using var api = new ApiFactoryWithFakes();
        using var apiWithHealthPort = api.WithWebHostBuilder(builder => builder.UseSetting(HealthConfiguration.HealthPortSetting, "8081"));
        var client = apiWithHealthPort.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await GetOnPortAsync(client, HealthConfiguration.LivePath, HealthPort)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetOnPortAsync(client, HealthConfiguration.ReadyPath, HealthPort)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetOnPortAsync(client, HealthConfiguration.LivePath, ApiPort)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetOnPortAsync(client, HealthConfiguration.TasksPath, ApiPort)).StatusCode);
        var supportRoute = "/api/support-requests/" + Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await GetOnPortAsync(client, supportRoute, HealthPort)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetOnPortAsync(client, supportRoute, ApiPort)).StatusCode);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("huit-mille")]
    [InlineData(" 8081")]
    public void UnreadableHealthPortStopsTheStartup(string setting)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [HealthConfiguration.HealthPortSetting] = setting })
            .Build();

        Assert.Throws<InvalidOperationException>(() => HealthConfiguration.ReadHealthPort(configuration));
    }

    // Sans réglage, les points de santé répondent sur le port de l'API, comme avant.
    [Fact]
    public void MissingHealthPortKeepsTheHealthEndpointsOnTheApiPort()
    {
        Assert.Null(HealthConfiguration.ReadHealthPort(new ConfigurationBuilder().Build()));
    }

    // La sonde échoue sans port, ou quand rien ne répond sur ce port : l'hébergeur redémarre alors le conteneur.
    [Fact]
    public async Task ProbeFailsWithoutPortOrWithoutAnswer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var freePort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [HealthConfiguration.HealthPortSetting] = freePort.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            .Build();

        Assert.Equal(1, await HealthProbe.RunAsync(new ConfigurationBuilder().Build()));
        Assert.Equal(1, await HealthProbe.RunAsync(configuration));
    }
}
