using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Clawbot.Infrastructure.Observability;

// OpenTelemetry tracing + metrics. ASP.NET Core instrumentation emits the
// http.server.request.duration histogram → per-route p95 (NFR-01 chat/analytics latency);
// HttpClient instrumentation traces downstream calls (Pancake/Meta/LLM); runtime metrics for GC/threads.
// Console exporter (opt-in via Otel:Console=true) for dev. OTLP exporter deferred until an
// audit-clean version is pinned — NuGetAudit gate flagged OTLP 1.9.0 (GHSA-4625-4j76-fww9).
public static class TelemetryModule
{
    private const string PancakeWebhookPrefix = "/webhooks/pancake/";
    private const string RedactedPancakeWebhookPath = "/webhooks/pancake/***";
    internal const string HttpServerRequestDurationInstrumentName = "http.server.request.duration";
    internal const double HttpServerDurationSloSeconds = 30d;

    private static readonly double[] HttpServerDurationHistogramBoundariesSeconds =
    {
        0.005d, 0.01d, 0.025d, 0.05d, 0.075d, 0.1d,
        0.25d, 0.5d, 0.75d, 1d, 2.5d, 5d, 7.5d,
        10d, 15d, HttpServerDurationSloSeconds, 60d
    };

    public static IServiceCollection AddClawbotTelemetry(
        this IServiceCollection services, IConfiguration cfg, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var consoleExport = string.Equals(cfg["Otel:Console"], "true", StringComparison.OrdinalIgnoreCase);

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(t =>
            {
                t.AddAspNetCoreInstrumentation(options =>
                {
                    options.EnrichWithHttpRequest = (activity, request) =>
                        RedactActivityPathTags(activity, request.Path.Value);
                    options.EnrichWithHttpResponse = (activity, response) =>
                        RedactActivityPathTags(activity, response.HttpContext.Request.Path.Value);
                }).AddHttpClientInstrumentation();
                if (consoleExport) t.AddConsoleExporter();
            })
            .WithMetrics(m =>
            {
                m.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddView(
                        HttpServerRequestDurationInstrumentName,
                        CreateHttpServerDurationHistogramConfiguration());

                if (consoleExport) m.AddConsoleExporter();
            });

        return services;
    }

    /// <summary>Masks the secret token segment in /webhooks/pancake/{token} paths before logging or tracing.</summary>
    public static string RedactPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return string.Empty;

        if (!path.StartsWith(PancakeWebhookPrefix, StringComparison.OrdinalIgnoreCase))
            return path;

        if (path.Length == PancakeWebhookPrefix.Length)
            return path;

        var queryIndex = path.IndexOf('?', PancakeWebhookPrefix.Length);
        if (queryIndex < 0)
            return RedactedPancakeWebhookPath;

        if (queryIndex == PancakeWebhookPrefix.Length)
            return path;

        return string.Concat(RedactedPancakeWebhookPath, path.AsSpan(queryIndex));
    }

    internal static void RedactActivityPathTags(Activity activity, string? requestPath)
    {
        var redacted = RedactPath(requestPath);
        if (string.Equals(redacted, requestPath ?? string.Empty, StringComparison.Ordinal))
            return;

        activity.SetTag("url.path", redacted);
        if (activity.GetTagItem("http.target") is not null)
            activity.SetTag("http.target", redacted);
    }

    internal static ExplicitBucketHistogramConfiguration CreateHttpServerDurationHistogramConfiguration() =>
        new() { Boundaries = HttpServerDurationHistogramBoundariesSeconds };
}
