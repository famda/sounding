using System.Diagnostics.Metrics;

namespace Sounding.Agent.Tests;

public sealed class AgentMetricsTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TickAgent Agent = new("host", "host", false, "container", "web", At);

    [Fact]
    public void Every_gauge_is_named_sounding()
    {
        var read = Read(Full());

        Assert.NotEmpty(read.Instruments);
        Assert.All(read.Instruments, name => Assert.StartsWith("sounding.", name));
    }

    [Fact]
    public void Figures_go_as_measured_and_percentages_as_ratios()
    {
        var read = Read(Full());

        Assert.Equal(0.5, read.Single("sounding.container.cpu.usage"));
        Assert.Equal(256d * 1024 * 1024, read.Single("sounding.container.memory.usage"));
        Assert.Equal(0.04, read.Single("sounding.container.cpu.throttled"), 6);
        Assert.Equal(0.375, read.Single("sounding.host.cpu.utilization"));
        Assert.Equal(3, read.Single("sounding.container.memory.events", ("sounding.memory.event", "oom_kill")));
    }

    [Fact]
    public void Each_item_of_a_list_is_a_series_of_its_own()
    {
        var read = Read(Full());

        Assert.Equal(0.25, read.Single("sounding.process.cpu.usage", ("process.pid", 1), ("process.executable.name", "nginx")));
        Assert.Equal(0.1, read.Single("sounding.process.cpu.usage", ("process.pid", 7), ("process.owner", "www-data")));
        Assert.Equal(1000, read.Single("sounding.container.disk.device.read.rate", ("system.device", "sda")));
        Assert.Equal(0.9, read.Single("sounding.host.cpu.core.utilization", ("cpu.logical_number", 3)), 6);
        Assert.Equal(12, read.Single("sounding.request.rate",
            ("network.protocol.name", "http"), ("sounding.request.operation", "GET /orders"), ("network.peer.port", 8080)));
        Assert.Equal(500, read.Single("sounding.peer.traffic.rate", ("network.peer.address", "10.0.0.9")));
    }

    [Fact]
    public void A_figure_the_agent_could_not_read_is_left_out()
    {
        var read = Read(Full() with { Usage = null });

        Assert.Empty(read.All("sounding.container.cpu.usage"));
        Assert.Equal(5, read.All("sounding.host.pressure").Count);
        Assert.DoesNotContain(read.All("sounding.host.pressure"), m => m.Tags["sounding.pressure.stall"] is "full" && m.Tags["sounding.pressure.resource"] is "cpu");
    }

    [Fact]
    public void The_hosts_volumes_come_from_the_agent_that_reads_them()
    {
        var volume = new DiskVolume("sdb1", "/data", "xfs", 100, 30, 70, 30, null);

        var read = Read(Full() with { HostDisks = [volume] });

        var usage = Assert.Single(read.All("sounding.host.filesystem.usage"));
        Assert.Equal(30, usage.Value);
        Assert.Equal("/data", usage.Tags["system.filesystem.mountpoint"]);
    }

    [Fact]
    public void Each_gauge_has_room_for_the_most_series_its_list_can_hold()
    {
        using var meter = new Meter("sounding.test." + Guid.NewGuid());
        using var metrics = new AgentMetrics(meter);
        var names = Collect(meter, () => metrics.Record(Full())).Instruments;

        Assert.Equal(1, metrics.SeriesLimit("sounding.container.cpu.usage"));
        Assert.Equal(1, metrics.SeriesLimit("sounding.host.memory.usage"));
        Assert.Equal(100, metrics.SeriesLimit("sounding.process.cpu.usage"));
        Assert.Equal(100, metrics.SeriesLimit("sounding.request.rate"));
        Assert.Equal(512, metrics.SeriesLimit("sounding.peer.traffic.rate"));
        Assert.Equal(15, metrics.SeriesLimit("sounding.thread.cpu.usage"));
        Assert.All(names, name => Assert.InRange(metrics.SeriesLimit(name), 1, 1024));
        Assert.True(names.Sum(metrics.SeriesLimit) < 15_000, $"{names.Sum(metrics.SeriesLimit)} series reserved");
    }

    private static Reading Read(TickRecord tick)
    {
        using var meter = new Meter("sounding.test." + Guid.NewGuid());
        using var metrics = new AgentMetrics(meter);
        return Collect(meter, () => metrics.Record(tick));
    }

    private static Reading Collect(Meter meter, Action? record = null)
    {
        var reading = new Reading();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter != meter) return;
            reading.Instruments.Add(instrument.Name);
            l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            reading.Measurements.Add(new Measured(instrument.Name, value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
        listener.Start();
        record?.Invoke();
        return reading;
    }

    private static TickRecord Full() => new(
        At,
        Agent,
        new ContainerUsage(12.5, 0.5, 2, 256L * 1024 * 1024, 1024L * 1024 * 1024, 1000, 2000, 3000, 4000, Detail: new ContainerDetail(
            Pressure: null,
            Throttling: new CpuThrottling(4, 40, 9),
            Cpuset: null,
            Tasks: 12,
            TasksLimit: 100,
            Memory: null,
            MemoryEvents: new MemoryEvents(0, 1, 2, 3),
            IoDevices: [new IoDevice("sda", 1000, 2000, 5, 7)],
            Gpus: [],
            GpuMemoryPeakBytes: null)),
        [
            new ProcessUsage(1, "nginx", "nginx -g daemon off;", "root", 0.25, 50, 2, null, null, null),
            new ProcessUsage(7, "nginx", "nginx: worker process", "www-data", 0.1, 20, 1, null, null, null),
        ],
        Network: new NetworkActivity("sockets", null, [], 3, [], [],
            Requests: [new RequestStats("http", "server", "10.0.0.9", null, 8080, "GET /orders", 12, 0, 4, 9, 100, 2000, 3)],
            Peers: [new Peer("tcp", "10.0.0.9", "api", 8080, true, true, null, false, 9000, 500, 60, 0)]),
        Host: new HostSnapshot(
            new SystemStats("node-1", null, 3600, [0.5, 0.4, 0.3]),
            new CpuStats(null, 4, 37.5, [10, 20, 30, 90]),
            new MemoryStats(16, 6, 10, 2, 0, 0, 37.5),
            new GpuStats(false, null, []),
            new DiskStats([new DiskVolume("root", "/", "ext4", 100, 40, 60, 40, null)], [], 100, 200),
            new NetworkStats(false, null, [], 0, 0),
            ContainerTotals.Empty,
            Pressure: new Pressure(1, null, 2, 3, 4, 5)));

    private sealed record Measured(string Name, double Value, Dictionary<string, object?> Tags);

    private sealed class Reading
    {
        public List<string> Instruments { get; } = [];
        public List<Measured> Measurements { get; } = [];

        public List<Measured> All(string name) => Measurements.Where(m => m.Name == name).ToList();

        public double Single(string name, params (string Key, object Value)[] tags) =>
            Assert.Single(All(name), m => tags.All(t => Equals(m.Tags.GetValueOrDefault(t.Key), t.Value))).Value;
    }
}
