using Microsoft.Extensions.Options;

// The destination is read before anything else, then every OTEL_* variable leaves the process: the application's
// settings must not change what the agent sends, nor reach the OpenTelemetry SDK, which reads some of them itself.
OtlpDestination destination;
try
{
    destination = OtlpDestination.Resolve(Environment.GetEnvironmentVariable);
}
catch (OtlpConfigurationException ex)
{
    using var loggers = LoggerFactory.Create(static l => l.AddConsole());
    loggers.CreateLogger("Sounding.Agent").LogError("Not reporting: {Problem}", ex.Message);
    return 1;
}
finally
{
    OtlpDestination.RemoveOtelVariables();
}

// No appsettings file or reload watchers: configuration comes from the environment only.
var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = args });
builder.Configuration.AddEnvironmentVariables(prefix: "SOUNDING_");
builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
builder.Logging.AddConsole();

builder.Services.Configure<AgentOptions>(builder.Configuration);
builder.Services.PostConfigure<AgentOptions>(o => o.CgroupPath = CgroupLocation.Resolve(o.CgroupPath, o.ProcPath));

builder.Services.AddSingleton(sp => HostIdentity.Create(sp.GetRequiredService<IOptions<AgentOptions>>().Value));
OtlpReporter.AddTo(builder, destination);

builder.Services.AddSingleton<CpuSampler>();
builder.Services.AddSingleton<MemorySampler>();
builder.Services.AddSingleton<DiskSampler>();
builder.Services.AddSingleton<NetworkSampler>();
builder.Services.AddSingleton<GpuSampler>();
builder.Services.AddSingleton<SystemSampler>();
builder.Services.AddSingleton<TemperatureSampler>();
builder.Services.AddSingleton<HostSampler>();
builder.Services.AddSingleton<CgroupSampler>();
builder.Services.AddSingleton<StorageSampler>();
builder.Services.AddSingleton<GpuMeterSampler>();
builder.Services.AddSingleton<ProcessSampler>();
builder.Services.AddSingleton<TrafficSampler>();
builder.Services.AddSingleton<LogSampler>();
builder.Services.AddSingleton<ExitReport>();

builder.Services.AddSingleton<CaptureChannel>();
builder.Services.AddHostedService(static sp => sp.GetRequiredService<CaptureChannel>());
builder.Services.AddHostedService<AgentService>();

var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Sounding.Agent");
if (app.Services.GetRequiredService<HostIdentity>().Warning is { } identityWarning)
{
    log.LogWarning("{Warning}", identityWarning);
}

log.LogInformation("Sending to {Endpoint}", destination.Logs.Endpoint.GetLeftPart(UriPartial.Path));
app.Run();
return 0;
