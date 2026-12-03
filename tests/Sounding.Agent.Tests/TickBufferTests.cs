using System.Text.Json;

namespace Sounding.Agent.Tests;

public sealed class TickBufferTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TickAgent Agent = new("host", "host", false, "container", "web", At);

    [Fact]
    public void Ticks_wait_oldest_first_until_committed()
    {
        var buffer = new TickBuffer(10, 1 << 20);
        buffer.Add(new Tick(TickAt(0)));
        buffer.Add(new Tick(TickAt(1)));
        buffer.Add(new Tick(TickAt(2)));

        var first = buffer.Peek(2);
        buffer.Commit(first[^1].Sequence);

        Assert.Equal([At, At.AddSeconds(1)], first.Select(t => Read(t.Json).At));
        Assert.Equal([At.AddSeconds(2)], buffer.Peek(10).Select(t => Read(t.Json).At));
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void A_waiting_tick_keeps_only_what_is_kept_over_time_once_a_newer_one_comes()
    {
        var buffer = new TickBuffer(10, 1 << 20);
        buffer.Add(new Tick(Full(0, keepProcesses: false)));
        buffer.Add(new Tick(Full(1, keepProcesses: true)));
        buffer.Add(new Tick(Full(2, keepProcesses: false)));

        var ticks = buffer.Peek(10).Select(t => Read(t.Json)).ToArray();

        Assert.Null(ticks[0].Processes);
        Assert.NotNull(ticks[1].Processes);
        Assert.All(ticks[..2], t =>
        {
            Assert.Null(t.Network);
            Assert.Null(t.HostNetwork);
            Assert.Null(t.HostDisks);
            Assert.NotNull(t.Host);
            Assert.Equal(512, t.Usage!.MemoryBytes);
            Assert.Null(t.Usage.Detail!.LargestPaths);
            Assert.Equal(12, t.Usage.Detail.Tasks);
            Assert.Single(t.Events!);
        });
        Assert.NotNull(ticks[2].Network);
        Assert.NotNull(ticks[2].Processes);
        Assert.NotNull(ticks[2].HostNetwork);
        Assert.NotNull(ticks[2].Usage!.Detail!.LargestPaths);
    }

    [Fact]
    public void The_oldest_ticks_go_first_past_the_count()
    {
        var buffer = new TickBuffer(3, 1 << 20);
        for (var i = 0; i < 5; i++) buffer.Add(new Tick(TickAt(i)));

        Assert.Equal([At.AddSeconds(2), At.AddSeconds(3), At.AddSeconds(4)], buffer.Peek(10).Select(t => Read(t.Json).At));
        Assert.Equal(2, buffer.TakeDropped());
        Assert.Equal(0, buffer.TakeDropped());
    }

    [Fact]
    public void The_oldest_ticks_go_first_past_the_memory_bound()
    {
        var buffer = new TickBuffer(1000, 20_000);
        for (var i = 0; i < 100; i++) buffer.Add(new Tick(Full(i, keepProcesses: true)));

        var left = buffer.Count;

        Assert.InRange(left, 2, 99);
        Assert.Equal(100 - left, buffer.TakeDropped());
        Assert.Equal(At.AddSeconds(99), Read(buffer.Peek(1000)[^1].Json).At);
    }

    [Fact]
    public void A_tick_sent_before_the_next_one_comes_is_not_kept()
    {
        var buffer = new TickBuffer(10, 1 << 20);
        buffer.Add(new Tick(Full(0, keepProcesses: false)));
        buffer.Commit(buffer.Peek(10)[^1].Sequence);

        buffer.Add(new Tick(Full(1, keepProcesses: false)));

        Assert.Equal([At.AddSeconds(1)], buffer.Peek(10).Select(t => Read(t.Json).At));
    }

    private static TickRecord TickAt(int second) => new(At.AddSeconds(second), Agent);

    private static TickRecord Full(int second, bool keepProcesses) => new(
        At.AddSeconds(second),
        Agent,
        new ContainerUsage(1, 0.5, null, 512, null, 0, 0, 0, 0, Detail: new ContainerDetail(
            null, null, null, Tasks: 12, null, null, null, [], [], null, LargestPaths: [new PathSize("/var/log", 1024, 3)])),
        [new ProcessUsage(1, "nginx", null, "root", 0.1, 1024, 1, null, null, null)],
        keepProcesses,
        new NetworkActivity("sockets", null, [], 0, [], []),
        new HostSnapshot(new SystemStats("node", "6.8", 1, null), null, null, new GpuStats(false, null, []),
            new DiskStats([], [], 0, 0), new NetworkStats(false, null, [], 0, 0), ContainerTotals.Empty, null, null, null),
        new NetworkStats(true, null, [], 10, 20),
        HostDisks: [new DiskVolume("data", "/data", "ext4", 100, 50, 50, 50, null)],
        Events: [new AgentEvent("process", "info", "Started nginx")]);

    private static TickRecord Read(string json) => JsonSerializer.Deserialize(json, SoundingJson.Stored.TickRecord)!;
}
