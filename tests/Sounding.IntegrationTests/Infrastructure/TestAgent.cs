using Sounding.Dashboard.Data;

namespace Sounding.IntegrationTests.Infrastructure;

// One agent process, as the dashboard sees it: the ticks it sends, stored by the dashboard's writer. A restart is a new
// agent process for the same container: a new StartedAt.
public sealed class TestAgent(NpgsqlDataSource dataSource, TickAgent agent)
{
    public TickAgent Agent => agent;
    public string HostId => agent.HostId;
    public string ContainerId => agent.ContainerId;

    public static TickAgent NewIdentity(string? hostId = null, string? hostName = null, string name = "web", string? warning = null)
    {
        hostId ??= $"host-{Guid.NewGuid():N}";
        return new TickAgent(hostId, hostName ?? hostId[..8], hostName is not null, $"container-{Guid.NewGuid():N}", name,
            StartedAt: Microseconds(DateTimeOffset.UtcNow), Kernel: "6.8.0-test", Warning: warning, CanCapture: true);
    }

    // Registered by its first tick, which carries no sample yet.
    public static async Task<TestAgent> StartAsync(NpgsqlDataSource dataSource, TickAgent? agent = null, DateTimeOffset? at = null)
    {
        var started = new TestAgent(dataSource, agent ?? NewIdentity());
        await started.WriteAsync(Samples.Tick(at ?? DateTimeOffset.UtcNow));
        return started;
    }

    // The same container's next agent process.
    public Task<TestAgent> RestartAsync(DateTimeOffset at) =>
        StartAsync(dataSource, agent with { StartedAt = agent.StartedAt.AddMinutes(1) }, at);

    public Task WriteAsync(params TickRecord[] ticks) =>
        Writer(dataSource).WriteAsync([.. ticks.Select(t => t with { Agent = agent })], TestContext.Current.CancellationToken);

    public Task StopAsync(ExitStatus? exit, DateTimeOffset? at = null) =>
        WriteAsync(Samples.Tick(at ?? DateTimeOffset.UtcNow) with { Stopped = true, Exit = exit });

    public static TickWriter Writer(NpgsqlDataSource dataSource) => new(dataSource, TestDatabase.Options);

    // PostgreSQL keeps microseconds: a time compared with a stored one has no finer part.
    public static DateTimeOffset Microseconds(DateTimeOffset at) => new(at.Ticks - at.Ticks % 10, at.Offset);
}
