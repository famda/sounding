using System.Collections;
using System.Globalization;

namespace Sounding.Agent.Reporting;

// Where one signal goes, and how.
public sealed record OtlpSignal(
    Uri Endpoint,
    bool Grpc,
    string? Headers,
    string? Certificate,
    string? ClientCertificate,
    string? ClientKey,
    bool Gzip,
    TimeSpan Timeout);

// Where the agent sends its data. The standard OTEL_EXPORTER_OTLP_* variables, often already set for the container's
// application, unless SOUNDING_OTLP_ENDPOINT is set: then only SOUNDING_OTLP_* apply, so the application's credentials
// never go to another endpoint. Dashboard is where packet captures are asked for: SOUNDING_DASHBOARD_URL, or the OTLP
// destination itself when it is reached over HTTP (a Sounding dashboard answers there; a collector doesn't).
public sealed record OtlpDestination(OtlpSignal Logs, OtlpSignal Metrics, Uri? Dashboard)
{
    // Whether the metrics go to the dashboard itself, which reads the ticks and drops metrics.
    public bool MetricsToDashboard => Dashboard is not null && !Metrics.Grpc && Metrics.Endpoint == new Uri(Dashboard, "v1/metrics");

    public const string Variables =
        "set OTEL_EXPORTER_OTLP_ENDPOINT (with OTEL_EXPORTER_OTLP_HEADERS for its key), or SOUNDING_OTLP_ENDPOINT to send " +
        "Sounding's data somewhere other than the application's (for the dashboard: http://<dashboard>:4318)";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public static OtlpDestination Resolve(Func<string, string?> environment)
    {
        string? Get(string name) => environment(name) is { Length: > 0 } value ? value.Trim() : null;

        var dashboard = Get("SOUNDING_DASHBOARD_URL") is { } url ? BaseUri("SOUNDING_DASHBOARD_URL", url) : null;
        if (Get("SOUNDING_OTLP_ENDPOINT") is { } own)
        {
            var root = BaseUri("SOUNDING_OTLP_ENDPOINT", own);
            OtlpSignal Own(string path) => new(
                Append(root, path), false, Get("SOUNDING_OTLP_HEADERS"), Get("SOUNDING_OTLP_CERTIFICATE"),
                Get("SOUNDING_OTLP_CLIENT_CERTIFICATE"), Get("SOUNDING_OTLP_CLIENT_KEY"), true, DefaultTimeout);
            return Checked(new OtlpDestination(Own("v1/logs"), Own("v1/metrics"), dashboard ?? root));
        }

        OtlpSignal? Standard(string signal, string path)
        {
            string? Setting(string name) => Get($"OTEL_EXPORTER_OTLP_{signal}_{name}") ?? Get($"OTEL_EXPORTER_OTLP_{name}");

            var grpc = Setting("PROTOCOL") switch
            {
                null or "http/protobuf" => false,
                "grpc" => true,
                var other => throw new OtlpConfigurationException(
                    $"OTEL_EXPORTER_OTLP_PROTOCOL '{other}' isn't supported: use http/protobuf or grpc"),
            };
            // A signal's own endpoint is used as it is; the shared one is a root the signal's path is added to (HTTP).
            var endpoint = Get($"OTEL_EXPORTER_OTLP_{signal}_ENDPOINT") is { } own
                ? Absolute($"OTEL_EXPORTER_OTLP_{signal}_ENDPOINT", own)
                : Get("OTEL_EXPORTER_OTLP_ENDPOINT") is { } shared
                    ? grpc ? Absolute("OTEL_EXPORTER_OTLP_ENDPOINT", shared) : Append(BaseUri("OTEL_EXPORTER_OTLP_ENDPOINT", shared), path)
                    : null;
            if (endpoint is null) return null;

            var timeout = Setting("TIMEOUT") is { } ms
                ? int.TryParse(ms, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                    ? TimeSpan.FromMilliseconds(value)
                    : throw new OtlpConfigurationException($"OTEL_EXPORTER_OTLP_TIMEOUT '{ms}' isn't a number of milliseconds")
                : DefaultTimeout;
            var gzip = Setting("COMPRESSION") switch
            {
                null or "gzip" => true,
                "none" => false,
                var other => throw new OtlpConfigurationException($"OTEL_EXPORTER_OTLP_COMPRESSION '{other}' isn't supported: use gzip or none"),
            };
            return new OtlpSignal(endpoint, grpc, Setting("HEADERS"), Setting("CERTIFICATE"), Setting("CLIENT_CERTIFICATE"),
                Setting("CLIENT_KEY"), gzip, timeout);
        }

        var logs = Standard("LOGS", "v1/logs") ?? throw new OtlpConfigurationException($"No OTLP destination: {Variables}");
        var metrics = Standard("METRICS", "v1/metrics") ?? logs with { Endpoint = Sibling(logs, "v1/metrics") };
        return Checked(new OtlpDestination(logs, metrics, dashboard ?? (logs.Grpc ? null : DashboardOf(logs.Endpoint))));
    }

    // Every OTEL_* variable leaves the agent's process once its destination is read: the OpenTelemetry SDK reads some
    // itself, and the application's (sampling, limits, retries to disk) must not change what the agent sends.
    public static void RemoveOtelVariables()
    {
        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
        {
            if (variable.Key is string name && name.StartsWith("OTEL_", StringComparison.Ordinal))
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }

    // The headers as OTLP writes them: key=value pairs, comma separated, values percent-encoded.
    public static IEnumerable<KeyValuePair<string, string>> ParseHeaders(string? headers)
    {
        foreach (var pair in (headers ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var split = pair.IndexOf('=');
            if (split <= 0) throw new OtlpConfigurationException("OTLP headers must be key=value pairs separated by commas");
            yield return new(pair[..split].Trim(), Uri.UnescapeDataString(pair[(split + 1)..].Trim()));
        }
    }

    private static OtlpDestination Checked(OtlpDestination destination)
    {
        foreach (var signal in (OtlpSignal[])[destination.Logs, destination.Metrics])
        {
            _ = ParseHeaders(signal.Headers).Count();
            if (signal.ClientCertificate is null != signal.ClientKey is null)
            {
                throw new OtlpConfigurationException("A client certificate needs its key, and a key its certificate");
            }
        }

        return destination;
    }

    private static Uri Absolute(string name, string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri
            : throw new OtlpConfigurationException($"{name} '{value}' isn't an http:// or https:// address");

    // A root that paths are added to: always ends with a slash.
    private static Uri BaseUri(string name, string value)
    {
        var uri = Absolute(name, value);
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri + "/");
    }

    private static Uri Append(Uri root, string path) => new(root, path);

    // The metrics endpoint beside a logs endpoint of its own (…/v1/logs → …/v1/metrics), or the same one for gRPC.
    private static Uri Sibling(OtlpSignal logs, string path) =>
        logs.Grpc ? logs.Endpoint : DashboardOf(logs.Endpoint) is { } root ? new Uri(root, path) : logs.Endpoint;

    private static Uri? DashboardOf(Uri logs) =>
        logs.AbsolutePath.EndsWith("/v1/logs", StringComparison.Ordinal)
            ? new Uri(logs, logs.AbsolutePath[..^"v1/logs".Length])
            : null;
}

public sealed class OtlpConfigurationException(string message) : Exception(message);
