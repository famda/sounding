using System.Globalization;
using Microsoft.Extensions.Options;

namespace Sounding.Agent.Sampling;

// What this agent reports about its host: the snapshot, and the parts only some agents can see (network, GPU, host
// disk), which the dashboard keeps from one agent each and merges into the snapshot it keeps.
public sealed record HostReport(HostSnapshot? Snapshot, NetworkStats? Network, GpuStats? Gpu, IReadOnlyList<DiskVolume>? Disks);

public sealed class HostSampler(
    CpuSampler cpu,
    MemorySampler memory,
    DiskSampler disk,
    NetworkSampler network,
    GpuSampler gpu,
    SystemSampler system,
    TemperatureSampler temperatures,
    IOptions<AgentOptions> options,
    ILogger<HostSampler> logger)
{
    private readonly PressureTracker _pressure = new(
        Path.Combine(options.Value.ProcPath, "pressure/cpu"),
        Path.Combine(options.Value.ProcPath, "pressure/memory"),
        Path.Combine(options.Value.ProcPath, "pressure/io"),
        cpuFullMeaningful: false);

    private readonly string _fileNrPath = Path.Combine(options.Value.ProcPath, "sys/fs/file-nr");
    private readonly HashSet<string> _failing = [];
    private bool _sampled;

    private static readonly NetworkStats NoNetwork = new(false, "Not available", [], 0, 0);
    private static readonly GpuStats NoGpu = new(false, "Not available", []);

    // What this agent can see of the host besides its system, CPU, memory and disks.
    public IReadOnlyList<string> Parts =>
    [
        .. network.CanSeeHost ? ["network"] : Array.Empty<string>(),
        .. gpu.HasGpu ? ["GPU"] : Array.Empty<string>(),
        .. disk.HasHostDisk ? ["host disk"] : Array.Empty<string>(),
    ];

    public HostReport Sample()
    {
        var networkStats = network.CanSeeHost ? Try("network", network.Sample) : null;
        var gpuStats = gpu.HasGpu && gpu.Sample() is { Available: true } sampled ? sampled : null;
        var volumes = disk.HasHostDisk ? Try("host disk", disk.SampleVolumes) : null;

        var snapshot = new HostSnapshot(
            Try("system", system.Sample) ?? new SystemStats("", null, null, null),
            Try("cpu", cpu.Sample),
            Try("memory", memory.Sample),
            NoGpu,
            Try("disk", disk.Sample) ?? new DiskStats([], [], 0, 0),
            NoNetwork,
            ContainerTotals.Empty,
            Try("pressure", _pressure.Sample),
            Try("temperatures", temperatures.Sample),
            Try("file handles", ReadFileHandles));
        // The first sample is a baseline for the rates.
        var baseline = !_sampled;
        _sampled = true;
        return new HostReport(baseline ? null : snapshot, networkStats, gpuStats, volumes);
    }

    private FileHandles? ReadFileHandles() =>
        File.Exists(_fileNrPath) && KernelFile.ReadAllText(_fileNrPath).Split((char[])['\t', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries) is [var allocated, var free, var max]
            ? new FileHandles(
                long.Parse(allocated, CultureInfo.InvariantCulture) - long.Parse(free, CultureInfo.InvariantCulture),
                long.Parse(max, CultureInfo.InvariantCulture))
            : null;

    private T? Try<T>(string part, Func<T?> sample) where T : class
    {
        try
        {
            var value = sample();
            if (_failing.Remove(part))
            {
                logger.LogInformation("Host {Part} readable again", part);
            }

            return value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_failing.Add(part))
            {
                logger.LogWarning("Host {Part} not available: {Message}", part, ex.Message);
            }

            return null;
        }
    }
}
