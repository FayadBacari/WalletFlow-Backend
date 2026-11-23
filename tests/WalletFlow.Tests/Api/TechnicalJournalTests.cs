using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace WalletFlow.Tests.Api;

// Vérifie le format du journal technique : du JSON, avec les scopes, pour que chaque ligne porte l'identifiant de sa requête.
public class TechnicalJournalTests
{
    [Fact]
    public void JournalIsWrittenInJsonWithTheRequestScopes()
    {
        using var api = new ApiFactoryWithFakes();

        var consoleOptions = api.Services.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>().CurrentValue;
        var jsonOptions = api.Services.GetRequiredService<IOptionsMonitor<JsonConsoleFormatterOptions>>().CurrentValue;

        Assert.Equal(ConsoleFormatterNames.Json, consoleOptions.FormatterName);
        Assert.True(jsonOptions.IncludeScopes);
        Assert.True(jsonOptions.UseUtcTimestamp);
    }
}
