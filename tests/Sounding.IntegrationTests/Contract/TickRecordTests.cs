using System.Text.Json;

namespace Sounding.IntegrationTests.Contract;

// Agents and dashboards of different versions read each other's ticks.
public sealed class TickRecordTests
{
    [Fact]
    public void A_tick_reads_back_as_it_was_sent()
    {
        var tick = new TickRecord(
            new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero),
            new TickAgent("host-1", "edge-1", true, "container-1", "web", new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero), "6.8.0", CanCapture: true),
            Events: [new AgentEvent("process", "info", "nginx started")],
            Stopped: true,
            Exit: new ExitStatus(137, null, 1.5));

        var read = JsonSerializer.Deserialize(JsonSerializer.Serialize(tick, SoundingJson.Stored.TickRecord), SoundingJson.Stored.TickRecord)!;

        Assert.Equal(tick.Agent, read.Agent);
        Assert.Equal((tick.At, true, tick.Exit), (read.At, read.Stopped, read.Exit));
        Assert.Equal(tick.Events, read.Events);
    }

    [Fact]
    public void Fields_a_newer_agent_adds_are_ignored_and_missing_ones_are_absent()
    {
        const string json = """
            {
              "at": "2026-12-02T10:00:00Z",
              "agent": { "hostId": "host-1", "hostName": "edge-1", "hostNameSet": false, "containerId": "container-1",
                         "name": "web", "startedAt": "2026-12-02T09:00:00Z", "somethingNew": { "nested": [1, 2] } },
              "somethingNewer": 42
            }
            """;

        var tick = JsonSerializer.Deserialize(json, SoundingJson.Stored.TickRecord)!;

        Assert.Equal("container-1", tick.Agent.ContainerId);
        Assert.Null(tick.Usage);
        Assert.Null(tick.Events);
        Assert.False(tick.KeepProcesses);
        Assert.False(tick.Agent.CanCapture);
    }
}
