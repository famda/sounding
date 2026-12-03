using Microsoft.Extensions.Options;

namespace Sounding.Agent;

// Sampling runs on its timer and never waits for the destination: each tick goes into a bounded buffer, and the sender
// sends what is there. While the destination can't be reached, ticks stay in the buffer (the oldest go first when it's
// full) and are sent, oldest first, once it can.
public sealed class AgentService(
    OtlpReporter reporter,
    CaptureChannel captures,
    HostSampler hostSampler,
    CgroupSampler cgroupSampler,
    StorageSampler storageSampler,
    GpuMeterSampler gpuMeterSampler,
    ProcessSampler processSampler,
    TrafficSampler trafficSampler,
    LogSampler logSampler,
    GpuSampler gpuSampler,
    SystemSampler systemSampler,
    ExitReport exitReport,
    HostIdentity identity,
    IOptions<AgentOptions> options,
    ILogger<AgentService> logger) : BackgroundService
{
    private static readonly DateTimeOffset ProcessStarted = new(System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime());

    private const long BufferBytes = 32L * 1024 * 1024;

    private readonly EventDetector _detector = new();

    private const string NetworkOff = "Turned off for this container (SOUNDING_SAMPLE_NETWORK=false): another container sharing its network reports it";

    // Containers of one Kubernetes pod share a network: one of them reports it, so the traffic isn't counted twice.
    private readonly bool _sampleNetwork = options.Value.SampleNetwork;
    private readonly bool _sampleHost = options.Value.SampleHost;

    private readonly TimeSpan _interval = TimeSpan.FromMilliseconds(Math.Max(250, options.Value.IntervalMilliseconds));
    private readonly HashSet<string> _failing = [];

    private readonly TickSender _sender = new(
        new TickBuffer(
            (int)Math.Max(1, Math.Max(1, options.Value.BufferMinutes) * 60_000L / Math.Max(250, options.Value.IntervalMilliseconds)), BufferBytes),
        reporter,
        logger);
    private readonly SemaphoreSlim _sampled = new(0);

    // The process history every 5 s, besides the latest list every tick. Counted in ticks: a deadline in time slips to
    // 6 s whenever a tick fires a few milliseconds early.
    private readonly int _processHistoryTicks = (int)Math.Max(1, Math.Round(5000.0 / Math.Max(250, options.Value.IntervalMilliseconds)));
    private long _ticks;

    private TickAgent? _agent;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Container {Name} ({ContainerId}) on host {HostName} ({HostId}), sampling every {Interval}",
            identity.Name, identity.ContainerId, identity.HostDisplayName, identity.HostId, _interval);
        if (_sampleHost && hostSampler.Parts.Count > 0)
        {
            logger.LogInformation("Sees the host's {Parts}", string.Join(", ", hostSampler.Parts));
        }

        return Task.WhenAll(SampleAsync(stoppingToken), SendAsync(stoppingToken));
    }

    private async Task SampleAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        do
        {
            try
            {
                var tick = Sample();
                reporter.Sampled(tick);
                _sender.Buffer.Add(new Tick(tick));
                if (_sampled.CurrentCount == 0) _sampled.Release();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Sampling failed: {Message}", ex.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    // Who is reporting: the same object every tick, unless whether it can capture changed.
    private TickAgent Agent()
    {
        var canCapture = captures.Available && trafficSampler.CanCapture;
        if (_agent is { } agent && agent.CanCapture == canCapture) return agent;
        return _agent = new TickAgent(
            identity.HostId, identity.HostDisplayName, identity.HostNameSet, identity.ContainerId, identity.Name, ProcessStarted,
            systemSampler.Kernel, identity.Warning, canCapture);
    }

    private TickRecord Sample()
    {
        var at = DateTimeOffset.UtcNow;
        var usage = Try("container usage", cgroupSampler.Sample, null);
        var storage = Try("container storage", storageSampler.Sample, null);
        var host = _sampleHost ? hostSampler.Sample() : null;
        var gpu = Try("GPU use", gpuMeterSampler.Sample, null);
        var (traffic, dns, network) = _sampleNetwork ? Try("network activity", trafficSampler.Sample, (null, null, null)) : (null, null, null);
        var processes = Try("processes", () => processSampler.Sample(gpu?.Processes ?? new Dictionary<int, ProcessGpu>()), []);
        processes = processes
            .Select(p => trafficSampler.PortsByPid.TryGetValue(p.Pid, out var ports) || trafficSampler.ConnectionsByPid.ContainsKey(p.Pid)
                ? p with { Ports = ports, Connections = trafficSampler.ConnectionsByPid.TryGetValue(p.Pid, out var open) ? open : null }
                : p)
            .ToList();
        var (logs, recentLogs) = logSampler.Sample();
        if (usage is not null)
        {
            usage = usage with
            {
                GpuPercent = gpu?.Percent,
                GpuMemoryBytes = gpu?.MemoryBytes,
                DiskUsedBytes = storage?.UsedBytes,
                Detail = usage.Detail is { } detail
                    ? detail with
                    {
                        Gpus = gpu?.Devices ?? [],
                        GpuMemoryPeakBytes = gpu?.PeakMemoryBytes,
                        GpuKernels = gpu?.Kernels,
                        GpuAllocationFailures = gpu?.AllocationFailures,
                        Traffic = traffic,
                        Dns = dns,
                        LargestPaths = storage?.LargestPaths,
                        FileCount = storage?.FileCount,
                        Mounts = storage?.Mounts,
                        DiskGrowthBytesPerHour = storage?.GrowthBytesPerHour,
                        DiskFreeBytes = storage?.FreeBytes,
                        OpenFiles = processSampler.OpenFilesTotal,
                        OpenFilesUncounted = processSampler.OpenFilesTotal is null ? null : processSampler.OpenFilesUncounted,
                        GrowingPaths = storage?.GrowingPaths,
                        LargestFiles = storage?.LargestFiles,
                        DeletedFiles = storage?.DeletedFiles,
                        Logs = logs,
                        RecentLogs = recentLogs,
                    }
                    : null,
            };
        }

        var events = _detector.Detect(usage?.Detail, processes, processSampler.Complete);
        events.AddRange(trafficSampler.TakeEvents());
        events.AddRange(gpuSampler.TakeEvents());

        return new TickRecord(
            at,
            Agent(),
            usage,
            processes,
            KeepProcesses: _ticks++ % _processHistoryTicks == 0 && processes.Count > 0,
            Network: network ?? new NetworkActivity("sockets", _sampleNetwork ? "Not available" : NetworkOff, [], 0, [], []),
            Host: host?.Snapshot,
            HostNetwork: host?.Network,
            HostGpu: host?.Gpu,
            HostDisks: host?.Disks,
            Events: events.Count > 0 ? events : null);
    }

    private async Task SendAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await _sampled.WaitAsync(stoppingToken);
            await _sender.SendAsync(stoppingToken);
        }
    }

    private T Try<T>(string part, Func<T> sample, T fallback)
    {
        try
        {
            var value = sample();
            if (_failing.Remove(part))
            {
                logger.LogInformation("{Part} readable again", part);
            }

            return value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_failing.Add(part))
            {
                logger.LogWarning("{Part} not available: {Message}", part, ex.Message);
            }

            return fallback;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        try
        {
            var exit = await exitReport.WaitAsync(TimeSpan.FromMilliseconds(500));
            // What was sampled last, then the stop.
            _sender.Buffer.Add(new Tick(new TickRecord(DateTimeOffset.UtcNow, Agent(), Stopped: true, Exit: exit)));
            await _sender.SendAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not report the container as stopped: {Message}", ex.Message);
        }
    }
}
