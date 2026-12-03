namespace Sounding.IntegrationTests.Infrastructure;

// Samples as an agent takes them, and the ticks that carry them.
public static class Samples
{
    public const long MiB = 1024 * 1024;
    public const long GiB = 1024 * MiB;

    public static ContainerDetail Detail() => new(
        Pressure: new Pressure(CpuSome: 1.5, CpuFull: 0.5, MemorySome: 2.5, MemoryFull: 0.25, IoSome: 3.5, IoFull: 0.75),
        Throttling: new CpuThrottling(ThrottledPercent: 4, ThrottledMillisecondsPerSecond: 40, ThrottledPeriodsTotal: 9),
        Cpuset: "0-3",
        Tasks: 12,
        TasksLimit: 100,
        Memory: new MemoryBreakdown(Anon: 100 * MiB, File: 50 * MiB, Kernel: 10 * MiB, Shmem: 0, Sock: 0, PeakBytes: 200 * MiB),
        MemoryEvents: new MemoryEvents(High: 0, Max: 0, Oom: 0, OomKill: 0),
        IoDevices: [new IoDevice("sda", 1000, 2000, ReadOpsPerSecond: 5, WriteOpsPerSecond: 7)],
        Gpus: [],
        GpuMemoryPeakBytes: null,
        Mounts: [new MountUsage("/data", "/dev/sda1", "ext4", false, 10 * GiB, 4 * GiB, null, null, 6 * GiB)]);

    public static ContainerUsage Usage(long memoryBytes = 256 * MiB, long? memoryLimitBytes = GiB, ContainerDetail? detail = null) => new(
        CpuPercentOfHost: 12.5, CpuCores: 0.5, CpuLimitCores: 2, memoryBytes, memoryLimitBytes,
        IoReadBytesPerSecond: 1000, IoWriteBytesPerSecond: 2000, NetReceiveBytesPerSecond: 3000, NetTransmitBytesPerSecond: 4000,
        Detail: detail);

    public static IReadOnlyList<ProcessUsage> Processes(DateTimeOffset startedAt) =>
    [
        new(1, "nginx", "nginx -g daemon off;", "root", 0.25, 50 * MiB, 2, null, null, null, State: "S", StartedAt: startedAt, ParentPid: 0),
        new(7, "nginx", "nginx: worker process", "www-data", 0.1, 20 * MiB, 1, null, null, null, State: "R", StartedAt: startedAt, ParentPid: 1),
    ];

    public static NetworkActivity Network() =>
        new("sockets", null, [], 0, [new Listener("tcp", "0.0.0.0", 80, false, 1, "nginx", "root")], []);

    public static HostSnapshot Host(double networkReceive = 111) => new(
        new SystemStats("node-1", "6.8.0-test", 3600, [0.5, 0.4, 0.3]),
        new CpuStats("Test CPU", 4, 37.5, [10, 20, 30, 90]),
        new MemoryStats(16 * GiB, 6 * GiB, 10 * GiB, 2 * GiB, 0, 0, 37.5),
        new GpuStats(false, "No GPU", []),
        new DiskStats([new DiskVolume("root", "/", "ext4", 100 * GiB, 40 * GiB, 60 * GiB, 40, null)], [], 100, 200),
        new NetworkStats(true, null, [], networkReceive, 222),
        ContainerTotals.Empty);

    public static NetworkStats HostNetwork(double receive) => new(true, null, [], receive, 6000);

    // A tick without its sender: TestAgent sets it.
    public static TickRecord Tick(
        DateTimeOffset at,
        ContainerUsage? usage = null,
        IReadOnlyList<ProcessUsage>? processes = null,
        HostSnapshot? host = null,
        IReadOnlyList<AgentEvent>? events = null,
        NetworkStats? hostNetwork = null) => new(
            TestAgent.Microseconds(at),
            Unsent,
            usage,
            processes ?? [],
            KeepProcesses: processes is { Count: > 0 },
            Network(),
            host,
            hostNetwork,
            Events: events);

    private static readonly TickAgent Unsent = new("", "", false, "", "", default);
}
