using Sounding.Dashboard.Data;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Agent;

// The captures table as the dashboard asks agents for captures and stores what they send back.
public sealed class CaptureTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private NpgsqlDataSource Db => database.DataSource;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request_notifies_the_dashboards_with_the_container()
    {
        var fleet = TestDatabase.Fleet(Db);
        var agent = await TestAgent.StartAsync(Db);
        await using var listener = await Db.OpenConnectionAsync(Cancel);
        string? payload = null;
        listener.Notification += (_, e) => payload = e.Payload;
        await using (var listen = new NpgsqlCommand($"listen {DatabaseSchema.CaptureChannel}", listener))
        {
            await listen.ExecuteNonQueryAsync(Cancel);
        }

        Assert.NotNull(await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel));

        Assert.True(await listener.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
        Assert.Equal(agent.ContainerId, payload);
    }

    [Fact]
    public async Task A_claimed_capture_runs_once()
    {
        var fleet = TestDatabase.Fleet(Db);
        var agent = await TestAgent.StartAsync(Db);
        var id = (await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel))!.Value;

        Assert.Equal(new CaptureOrder(id, 10), await fleet.ClaimCaptureAsync(agent.ContainerId, Cancel));
        Assert.Null(await fleet.ClaimCaptureAsync(agent.ContainerId, Cancel));
        Assert.Equal("running", Assert.Single(await fleet.GetCapturesAsync(agent.ContainerId, Cancel)).Status);
    }

    [Fact]
    public async Task A_container_takes_one_capture_at_a_time()
    {
        var fleet = TestDatabase.Fleet(Db);
        var agent = await TestAgent.StartAsync(Db);

        Assert.NotNull(await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel));
        Assert.Null(await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel));
    }

    [Fact]
    public async Task Only_a_running_capture_of_that_container_is_finished()
    {
        var fleet = TestDatabase.Fleet(Db);
        var agent = await TestAgent.StartAsync(Db);
        var id = (await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel))!.Value;

        Assert.False(await fleet.FinishCaptureAsync(id, agent.ContainerId, new byte[] { 1 }, 1, Cancel));
        await fleet.ClaimCaptureAsync(agent.ContainerId, Cancel);
        Assert.False(await fleet.FinishCaptureAsync(id, "another-container", new byte[] { 1 }, 1, Cancel));
        Assert.True(await fleet.FinishCaptureAsync(id, agent.ContainerId, null, 0, Cancel));
        Assert.False(await fleet.FinishCaptureAsync(id, agent.ContainerId, new byte[] { 1 }, 1, Cancel));

        Assert.Equal("failed", Assert.Single(await fleet.GetCapturesAsync(agent.ContainerId, Cancel)).Status);
        Assert.Null(await fleet.GetCaptureFileAsync(id, Cancel));
    }

    [Fact]
    public async Task A_request_no_agent_claimed_in_two_minutes_fails()
    {
        var fleet = TestDatabase.Fleet(Db);
        var agent = await TestAgent.StartAsync(Db);
        var id = (await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel))!.Value;
        await Sql.ExecuteAsync(Db, "update captures set requested_at = now() - interval '3 minutes' where capture_id = @id", ("id", id));

        Assert.Null(await fleet.ClaimCaptureAsync(agent.ContainerId, Cancel));
        Assert.Equal("failed", Assert.Single(await fleet.GetCapturesAsync(agent.ContainerId, Cancel)).Status);
    }
}
