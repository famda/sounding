using Sounding.Dashboard.Data;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Agent;

public sealed class RegistrationTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private NpgsqlDataSource Db => database.DataSource;

    [Fact]
    public async Task The_first_tick_records_the_host_the_container_and_a_started_event()
    {
        var identity = TestAgent.NewIdentity(hostName: "edge-1", name: "web");
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, identity, at);

        var host = await Sql.RowAsync(Db, "select display_name, kernel from hosts where host_id = @id", ("id", agent.HostId));
        Assert.Equal(["edge-1", "6.8.0-test"], host);
        var container = await Sql.RowAsync(Db,
            "select host_id, name, restarts, stopped_at, process_started_at, can_capture from containers where container_id = @id",
            ("id", agent.ContainerId));
        Assert.Equal([agent.HostId, "web", 0, null, identity.StartedAt.UtcDateTime, true], container);
        Assert.Equal(["lifecycle info Started"], await EventsAsync(agent.ContainerId));
        Assert.Equal(TestAgent.Microseconds(at).UtcDateTime, await Sql.ScalarAsync<DateTime>(Db, "select ts from events where container_id = @id", ("id", agent.ContainerId)));

        var fleet = await TestDatabase.Fleet(Db).GetFleetAsync(TestContext.Current.CancellationToken);
        var shown = Assert.Single(fleet.Hosts, h => h.HostId == agent.HostId);
        Assert.True(shown.Online);
        Assert.Equal("edge-1", shown.DisplayName);
        var state = Assert.Single(shown.Containers);
        Assert.Equal((agent.ContainerId, ContainerStatus.Online, "web"), (state.ContainerId, state.Status, state.Name));
        Assert.Null(state.Usage);
    }

    [Fact]
    public async Task Another_agent_on_the_host_keeps_its_configured_name_and_kernel()
    {
        var named = TestAgent.NewIdentity(hostName: "edge-1");
        await TestAgent.StartAsync(Db, named);
        await TestAgent.StartAsync(Db, TestAgent.NewIdentity(hostId: named.HostId) with { Kernel = null });

        var host = await Sql.RowAsync(Db, "select display_name, kernel from hosts where host_id = @id", ("id", named.HostId));
        Assert.Equal(["edge-1", "6.8.0-test"], host);
        Assert.Equal(2L, await Sql.ScalarAsync<long>(Db, "select count(*) from containers where host_id = @id", ("id", named.HostId)));
    }

    [Fact]
    public async Task An_identity_warning_is_recorded_as_an_event()
    {
        var agent = await TestAgent.StartAsync(Db, TestAgent.NewIdentity(warning: "No pod UID: set POD_UID"));

        Assert.Equal(["identity warning No pod UID: set POD_UID", "lifecycle info Started"], await EventsAsync(agent.ContainerId));
    }

    [Fact]
    public async Task Later_ticks_of_the_same_process_count_no_restart()
    {
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at);
        await agent.WriteAsync(Samples.Tick(at.AddSeconds(1), Samples.Usage()));
        await agent.WriteAsync(Samples.Tick(at.AddSeconds(2), Samples.Usage()));

        Assert.Equal(0, await Sql.ScalarAsync<int>(Db, "select restarts from containers where container_id = @id", ("id", agent.ContainerId)));
        Assert.Equal(["lifecycle info Started"], await EventsAsync(agent.ContainerId));
    }

    [Fact]
    public async Task A_new_process_counts_a_restart_and_reports_a_stop_near_the_memory_limit()
    {
        var at = DateTimeOffset.UtcNow;
        var previous = await TestAgent.StartAsync(Db, at: at);
        await previous.WriteAsync(Samples.Tick(at.AddSeconds(1), Samples.Usage(memoryBytes: 970 * Samples.MiB, memoryLimitBytes: Samples.GiB)));

        var agent = await previous.RestartAsync(at.AddSeconds(3));

        Assert.Equal(1, await Sql.ScalarAsync<int>(Db, "select restarts from containers where container_id = @id", ("id", agent.ContainerId)));
        var restart = Assert.Single(await EventsAsync(agent.ContainerId), e => e.StartsWith("lifecycle warning", StringComparison.Ordinal));
        Assert.Equal(
            "lifecycle warning Restarted after stopping without warning, possibly out of memory: its last sample, 2 s before this start, had memory at 95% of its limit",
            restart);
        Assert.Equal(2, (await EventsAsync(agent.ContainerId)).Count(e => e == "lifecycle info Started"));
        var fleet = await TestDatabase.Fleet(Db).GetFleetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, fleet.Hosts.Single(h => h.HostId == agent.HostId).Containers.Single().Restarts);
    }

    [Fact]
    public async Task A_new_process_long_after_its_last_sample_is_not_called_out_of_memory()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-20);
        var previous = await TestAgent.StartAsync(Db, at: at);
        await previous.WriteAsync(Samples.Tick(at, Samples.Usage(memoryBytes: 970 * Samples.MiB, memoryLimitBytes: Samples.GiB)));

        var agent = await previous.RestartAsync(at.AddMinutes(10));

        Assert.Contains(
            "lifecycle warning Restarted after stopping without warning: killed at once (forced, or out of memory), or its host stopped; its last sample, 10 min before this start, had memory at 95% of its limit",
            await EventsAsync(agent.ContainerId));
    }

    [Fact]
    public async Task A_new_process_without_samples_reports_a_stop_without_evidence()
    {
        var previous = await TestAgent.StartAsync(Db);

        var agent = await previous.RestartAsync(DateTimeOffset.UtcNow);

        Assert.Contains(
            "lifecycle warning Restarted after stopping without warning: killed at once (forced, or out of memory), or its host stopped",
            await EventsAsync(agent.ContainerId));
    }

    [Fact]
    public async Task A_container_that_stopped_cleanly_restarts_without_a_warning()
    {
        var previous = await TestAgent.StartAsync(Db);
        await previous.StopAsync(new ExitStatus(0, null, 0.5));

        var agent = await previous.RestartAsync(DateTimeOffset.UtcNow);

        var container = await Sql.RowAsync(Db, "select restarts, stopped_at from containers where container_id = @id", ("id", agent.ContainerId));
        Assert.Equal([1, null], container);
        Assert.DoesNotContain(await EventsAsync(agent.ContainerId), e => e.Contains("without warning", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_new_process_fails_the_captures_its_previous_run_left_running()
    {
        var previous = await TestAgent.StartAsync(Db);
        await Sql.ExecuteAsync(Db,
            "insert into captures (container_id, seconds, status, started_at) values (@id, 10, 'running', now())", ("id", previous.ContainerId));

        var agent = await previous.RestartAsync(DateTimeOffset.UtcNow);

        var capture = await Sql.RowAsync(Db, "select status, finished_at is not null from captures where container_id = @id", ("id", agent.ContainerId));
        Assert.Equal(["failed", true], capture);
    }

    [Fact]
    public async Task Two_dashboards_storing_a_restart_at_once_report_it_once()
    {
        var previous = await TestAgent.StartAsync(Db);
        var next = new TestAgent(Db, previous.Agent with { StartedAt = previous.Agent.StartedAt.AddMinutes(1) });
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage());

        await Task.WhenAll(next.WriteAsync(tick), next.WriteAsync(tick), next.WriteAsync(tick));

        Assert.Equal(1, await Sql.ScalarAsync<int>(Db, "select restarts from containers where container_id = @id", ("id", next.ContainerId)));
        var events = await EventsAsync(next.ContainerId);
        Assert.Single(events, e => e.Contains("without warning", StringComparison.Ordinal));
        Assert.Equal(2, events.Count(e => e == "lifecycle info Started"));
    }

    private async Task<List<string>> EventsAsync(string containerId)
    {
        await using var command = Db.CreateCommand("select kind || ' ' || level || ' ' || message from events where container_id = @id order by ts, kind");
        command.Parameters.AddWithValue("id", containerId);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var events = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken)) events.Add(reader.GetString(0));
        return events;
    }
}
