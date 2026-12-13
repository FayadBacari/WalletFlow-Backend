using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace WalletFlow.ServiceDefaults;

// Réglages communs des services : télémétrie OpenTelemetry, contrôles de santé, résilience des appels HTTP.
public static class ExtensionsServiceDefaults
{
    // Ajoute la télémétrie, les contrôles de santé et la résilience par défaut.
    public static TBuilder AjouterServiceDefaults<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(journal =>
        {
            journal.IncludeFormattedMessage = true;
            journal.IncludeScopes = true;
        });

        builder.Services.AddOpenTelemetry()
            .WithMetrics(mesures => mesures
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("Wolverine:WalletFlow"))
            .WithTracing(traces => traces
                .AddSource(builder.Environment.ApplicationName)
                .AddSource("Wolverine")
                .AddAspNetCoreInstrumentation(o => o.Filter = contexte => !contexte.Request.Path.StartsWithSegments("/sante", StringComparison.Ordinal))
                .AddHttpClientInstrumentation()
                .AddSource("Npgsql"));

        // L'export n'est actif que si un collecteur est configuré (tableau de bord Aspire en local).
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        builder.Services.AddHealthChecks().AddCheck("processus", () => HealthCheckResult.Healthy(), ["vivant"]);

        // Reprises, disjoncteur et délais sur tous les clients HTTP ; jamais de reprise automatique d'un POST.
        builder.Services.ConfigureHttpClientDefaults(http =>
            http.AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods()));

        return builder;
    }

    // Points de santé : /sante/vivant (le processus répond) et /sante/pret (la base répond).
    public static WebApplication MapperSante(this WebApplication application)
    {
        application.MapHealthChecks("/sante/vivant", new HealthCheckOptions { Predicate = c => c.Tags.Contains("vivant") })
            .AllowAnonymous();
        application.MapHealthChecks("/sante/pret", new HealthCheckOptions
        {
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status200OK,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
        }).AllowAnonymous();
        return application;
    }
}
