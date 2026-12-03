using System.Collections;
using System.Diagnostics.Metrics;
using System.Reflection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Sounding.Agent.Reporting;

// What the agent sends: each tick as a log record holding its JSON (what the Sounding dashboard stores), its events as
// readable log records, and gauges of all its figures for other tools. Records leave only when flushed, a request each.
public sealed class OtlpReporter
{
    public const string Category = "Sounding.Otlp";
    public const string MeterName = "Sounding";

    public static readonly string Version =
        typeof(OtlpReporter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { } version
            ? version.Split('+')[0]
            : "0.0.0";

    private static readonly EventId TickEvent = new(1, "sounding.tick");
    private static readonly EventId AgentEvent = new(2, "sounding.event");

    private readonly ILogger _records;
    private readonly LoggerProvider _logs;
    private readonly MeterProvider _meters;
    private readonly int _flushTimeout;
    private readonly AgentMetrics _metrics;
    private volatile bool _toDashboard;
    private volatile TickRecord? _latest;

    public OtlpReporter(
        ILoggerFactory loggers, LoggerProvider logs, MeterProvider meters, AgentMetrics metrics, OtlpDestination destination, OtlpWatches watches)
    {
        _records = loggers.CreateLogger(Category);
        _logs = logs;
        _meters = meters;
        _metrics = metrics;
        Watch = watches.Logs;
        watches.Logs.Logger = watches.Metrics.Logger = loggers.CreateLogger("Sounding.Agent");
        // The exporter retries within its timeout; the flush waits a little longer for it.
        _flushTimeout = (int)Math.Min(int.MaxValue, destination.Logs.Timeout.TotalMilliseconds * 2 + 1000);
        // Metrics bound for what may be the dashboard wait until the capture channel finds it isn't one.
        _toDashboard = destination.MetricsToDashboard;
    }

    public ExportWatch Watch { get; }

    // Each event goes out with the next flush, once: the tick that carries it is what the dashboard stores.
    public void Sampled(TickRecord tick)
    {
        _latest = tick;
        foreach (var e in tick.Events ?? [])
        {
            _records.Log(e.Level switch { "error" => LogLevel.Error, "warning" => LogLevel.Warning, _ => LogLevel.Information },
                AgentEvent, new EventState(e), null, static (s, _) => s.Message);
        }
    }

    public void Add(string tickJson) =>
        _records.Log(LogLevel.Information, TickEvent, new TickState(tickJson), null, static (_, _) => "Sounding tick");

    // Sends what was added since the last flush; true once the destination took it (a 2xx).
    public bool Flush()
    {
        var requests = Watch.Requests;
        return _logs.ForceFlush(_flushTimeout) && Watch.DeliveredSince(requests);
    }

    // Whether the metrics would go to a Sounding dashboard, which drops them: set by the capture channel's answers.
    public bool ToDashboard { get => _toDashboard; set => _toDashboard = value; }

    // The latest sample's figures, recorded only when they go out.
    public void FlushGauges()
    {
        if (_toDashboard || _latest is not { } tick) return;
        _metrics.Record(tick);
        _meters.ForceFlush(_flushTimeout);
    }

    // The SDK, built by the host: records only from the reporter's category, flushed by the reporter alone.
    public static void AddTo(IHostApplicationBuilder builder, OtlpDestination destination)
    {
        var watches = new OtlpWatches();
        // Created before the meter provider, so its view knows each gauge's series limit when it subscribes.
        var metrics = new AgentMetrics(new Meter(MeterName, Version));
        builder.Services.AddSingleton(_ => metrics);
        builder.Services.AddSingleton(destination);
        builder.Services.AddSingleton(watches);
        builder.Services.AddSingleton<OtlpReporter>();

        var logsHandler = OtlpHttp.Handler(destination.Logs);
        var metricsHandler = OtlpHttp.Handler(destination.Metrics);
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r
                .AddService("sounding-agent", serviceVersion: Version, autoGenerateServiceInstanceId: false)
                .AddDetector(static sp => new AgentResource(sp.GetRequiredService<HostIdentity>())))
            .WithMetrics(m => m
                .AddMeter(MeterName)
                .AddView(instrument => instrument.Meter.Name == MeterName
                    ? new MetricStreamConfiguration { CardinalityLimit = metrics.SeriesLimit(instrument.Name) }
                    : null)
                .AddOtlpExporter((exporter, reader) =>
                {
                    Configure(exporter, destination.Metrics, () => watches.Metrics.Wrap(metricsHandler()));
                    reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = int.MaxValue;
                    // Delta lets the SDK forget a process or peer once a sample no longer has it, rather than keep each one for good.
                    reader.TemporalityPreference = MetricReaderTemporalityPreference.Delta;
                }))
            .WithLogging(
                l => l.AddOtlpExporter((exporter, processor) =>
                {
                    Configure(exporter, destination.Logs, () => watches.Logs.Wrap(logsHandler()));
                    // One request per flush: nothing leaves on a timer or because the batch filled.
                    processor.BatchExportProcessorOptions.ScheduledDelayMilliseconds = int.MaxValue;
                    processor.BatchExportProcessorOptions.MaxQueueSize = 16_384;
                    processor.BatchExportProcessorOptions.MaxExportBatchSize = 16_384;
                }),
                static o => o.IncludeFormattedMessage = true);
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(null, LogLevel.None);
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(Category, LogLevel.Information);
        builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>(Category, LogLevel.None);
    }

    private static void Configure(OtlpExporterOptions exporter, OtlpSignal signal, Func<HttpMessageHandler> handler)
    {
        exporter.Protocol = signal.Grpc ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf;
        exporter.Endpoint = signal.Endpoint;
        exporter.TimeoutMilliseconds = (int)signal.Timeout.TotalMilliseconds;
        exporter.Compression = signal.Gzip ? OtlpExportCompression.GZip : OtlpExportCompression.None;
        exporter.HttpClientFactory = () => new HttpClient(handler()) { Timeout = signal.Timeout };
    }

    private sealed class AgentResource(HostIdentity identity) : IResourceDetector
    {
        public Resource Detect() => new([
            new("service.instance.id", identity.ContainerId),
            new("host.id", identity.HostId),
            new("host.name", identity.HostDisplayName),
            new("container.id", identity.ContainerId),
            new("container.name", identity.Name),
        ]);
    }

    // One attribute: the tick's JSON goes once, not again as the body.
    private readonly struct TickState(string json) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public int Count => 1;
        public KeyValuePair<string, object?> this[int index] => new("sounding.tick", json);
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() { yield return this[0]; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private readonly struct EventState(AgentEvent e) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public string Message => e.Message;
        public int Count => 2;
        public KeyValuePair<string, object?> this[int index] => index == 0 ? new("sounding.kind", e.Kind) : new("sounding.level", e.Level);

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
        {
            yield return this[0];
            yield return this[1];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

public sealed class OtlpWatches
{
    public ExportWatch Logs { get; } = new("samples");
    public ExportWatch Metrics { get; } = new("gauges");
}
