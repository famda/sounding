using Sounding.Dashboard.Api;
using Sounding.Dashboard.Data;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Agent;

public sealed class SampleWriteTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private NpgsqlDataSource Db => database.DataSource;
    private FleetRepository Fleet => TestDatabase.Fleet(Db);
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_container_sample_is_stored_with_a_column_for_each_charted_detail()
    {
        var agent = await TestAgent.StartAsync(Db);
        await agent.WriteAsync(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage(detail: Samples.Detail())));

        var row = await Sql.RowAsync(Db, """
            select cpu_cores, cpu_percent_of_host, cpu_limit_cores, memory_bytes, memory_limit_bytes, net_rx_bps,
                   cpu_pressure, memory_pressure, throttled, tasks, anon, read_ops, write_ops
            from container_samples where container_id = @id
            """, ("id", agent.ContainerId));
        Assert.Equal([0.5, 12.5, 2.0, 256 * Samples.MiB, Samples.GiB, 3000.0, 1.5, 2.5, 4.0, 12.0, 100.0 * Samples.MiB, 5.0, 7.0], row);

        var history = await Fleet.GetContainerHistoryAsync(agent.ContainerId, Hour, Cancel);
        Assert.Equal([0.5], history.CpuCores);
        Assert.Equal([256.0 * Samples.MiB], history.MemoryBytes);
        var detail = await Fleet.GetContainerDetailHistoryAsync(agent.ContainerId, Hour, Cancel);
        Assert.Equal([1.5], detail.Columns["cpuPressure"]);
        Assert.Equal([7.0], detail.Columns["writeOps"]);
    }

    [Fact]
    public async Task The_fleet_shows_the_newest_sample_with_its_full_detail()
    {
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-2));
        await agent.WriteAsync(
            Samples.Tick(at.AddSeconds(-1), Samples.Usage(memoryBytes: 100 * Samples.MiB, detail: Samples.Detail())),
            Samples.Tick(at, Samples.Usage(detail: Samples.Detail()), Samples.Processes(at.AddMinutes(-5))));

        var fleet = await Fleet.GetFleetAsync(Cancel);
        var container = fleet.Hosts.Single(h => h.HostId == agent.HostId).Containers.Single();
        Assert.Equal(ContainerStatus.Online, container.Status);
        Assert.Equal(TestAgent.Microseconds(at), container.SampledAt);
        var usage = Assert.IsType<ContainerUsage>(container.Usage);
        Assert.Equal(256 * Samples.MiB, usage.MemoryBytes);
        // Charted values come from the sample, the rest (the cpuset, the mounts) from the container's latest.
        Assert.Equal(1.5, usage.Detail?.Pressure?.CpuSome);
        Assert.Equal("0-3", usage.Detail?.Cpuset);
        Assert.Equal("/data", Assert.Single(usage.Detail?.Mounts ?? []).MountPoint);

        var network = Assert.Single(await Fleet.GetNetworkAsync(agent.HostId, Cancel));
        Assert.Equal(80, Assert.Single(network.Network.Listening).Port);
    }

    [Fact]
    public async Task Process_history_keeps_a_row_for_each_process()
    {
        var started = DateTimeOffset.UtcNow.AddMinutes(-5);
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        await agent.WriteAsync(Samples.Tick(at, Samples.Usage(), Samples.Processes(started)));

        var containers = await Fleet.GetHostProcessesAtAsync(agent.HostId, at, Cancel);

        var processes = Assert.Single(containers, c => c.ContainerId == agent.ContainerId).Processes.OrderBy(p => p.Pid).ToArray();
        Assert.Equal([(1, "nginx", 0), (7, "nginx", 1)], processes.Select(p => (p.Pid, p.Name, p.ParentPid ?? -1)));
        Assert.Equal(("nginx: worker process", "www-data", 20 * Samples.MiB, "R"), (processes[1].CommandLine, processes[1].User, processes[1].MemoryBytes, processes[1].State));
        Assert.Equal(started.ToUnixTimeMilliseconds(), processes[1].StartedAt?.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task Processes_are_kept_as_history_only_when_the_tick_says_so()
    {
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        await agent.WriteAsync(Samples.Tick(at, Samples.Usage(), Samples.Processes(at)) with { KeepProcesses = false });

        Assert.Equal(0L, await Sql.ScalarAsync<long>(Db, "select count(*) from process_samples where container_id = @id", ("id", agent.ContainerId)));
        Assert.Equal(2, await Sql.ScalarAsync<int>(Db, "select jsonb_array_length(processes) from containers where container_id = @id", ("id", agent.ContainerId)));
    }

    [Fact]
    public async Task The_host_sample_takes_fresh_parts_and_adds_the_containers_totals()
    {
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        await agent.WriteAsync(Samples.Tick(at, Samples.Usage(), host: Samples.Host(networkReceive: 111), hostNetwork: Samples.HostNetwork(5000)));

        var host = (await Fleet.GetFleetAsync(Cancel)).Hosts.Single(h => h.HostId == agent.HostId);
        Assert.Equal(agent.ContainerId, host.LeaderContainerId);
        var latest = Assert.IsType<HostSample>(host.Latest);
        Assert.Equal((agent.ContainerId, TestAgent.Microseconds(at)), (latest.ReportedBy, latest.Timestamp));
        Assert.Equal(5000, latest.Snapshot.Network.ReceiveBytesPerSecond);
        Assert.Equal(new ContainerTotals(1, 12.5, 0.5, 256 * Samples.MiB), latest.Snapshot.Containers);

        var row = await Sql.RowAsync(Db, "select cpu_percent, memory_used, net_rx, cores from host_samples where host_id = @id", ("id", agent.HostId));
        Assert.Equal([37.5, 6.0 * Samples.GiB, 5000.0], row[..3]);
        Assert.Equal([10.0, 20.0, 30.0, 90.0], Assert.IsAssignableFrom<IEnumerable<double>>(row[3]));
        var part = await Sql.RowAsync(Db, "select container_id from host_parts where host_id = @id and part = 'network'", ("id", agent.HostId));
        Assert.Equal([agent.ContainerId], part);

        var history = await Fleet.GetHostHistoryAsync(agent.HostId, Hour, Cancel);
        Assert.Equal([37.5], history.Cpu);
        Assert.Equal([10.0, 20.0, 30.0, 90.0], Assert.Single(history.Cores)!);
    }

    [Fact]
    public async Task A_part_another_agent_on_the_host_sampled_replaces_the_snapshots()
    {
        var at = DateTimeOffset.UtcNow;
        var sampler = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        var network = await TestAgent.StartAsync(Db, TestAgent.NewIdentity(hostId: sampler.HostId, name: "proxy"), at.AddSeconds(-1));
        await network.WriteAsync(Samples.Tick(at, Samples.Usage(), hostNetwork: Samples.HostNetwork(7000)));
        await sampler.WriteAsync(Samples.Tick(at, Samples.Usage(), host: Samples.Host(networkReceive: 111)));

        var latest = (await Fleet.GetFleetAsync(Cancel)).Hosts.Single(h => h.HostId == sampler.HostId).Latest!;
        Assert.Equal(7000, latest.Snapshot.Network.ReceiveBytesPerSecond);
        Assert.Equal(2, latest.Snapshot.Containers.Count);
    }

    [Fact]
    public async Task One_agents_copy_of_the_host_is_kept_while_it_sends_one()
    {
        var at = DateTimeOffset.UtcNow;
        var first = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        var second = await TestAgent.StartAsync(Db, TestAgent.NewIdentity(hostId: first.HostId), at.AddSeconds(-1));

        for (var i = 0; i < 3; i++)
        {
            await first.WriteAsync(Samples.Tick(at.AddSeconds(i), Samples.Usage(), host: Samples.Host(), hostNetwork: Samples.HostNetwork(5000)));
            await second.WriteAsync(Samples.Tick(at.AddSeconds(i + 0.5), Samples.Usage(), host: Samples.Host(), hostNetwork: Samples.HostNetwork(7000)));
        }

        var host = await Sql.RowAsync(Db, "select leader_container_id, latest_container_id, latest_ts from hosts where host_id = @id", ("id", first.HostId));
        Assert.Equal([first.ContainerId, first.ContainerId, TestAgent.Microseconds(at.AddSeconds(2)).UtcDateTime], host);
        Assert.Equal(3L, await Sql.ScalarAsync<long>(Db, "select count(*) from host_samples where host_id = @id", ("id", first.HostId)));
        Assert.Equal(5000.0, await Sql.ScalarAsync<double>(Db, "select (data ->> 'receiveBytesPerSecond')::float8 from host_parts where host_id = @id", ("id", first.HostId)));
    }

    [Fact]
    public async Task Another_agent_takes_over_the_host_once_the_kept_copy_is_stale()
    {
        var at = DateTimeOffset.UtcNow.AddSeconds(-20);
        var first = await TestAgent.StartAsync(Db, at: at);
        var second = await TestAgent.StartAsync(Db, TestAgent.NewIdentity(hostId: first.HostId), at);
        await first.WriteAsync(Samples.Tick(at, Samples.Usage(), host: Samples.Host(), hostNetwork: Samples.HostNetwork(5000)));

        await second.WriteAsync(Samples.Tick(at.AddSeconds(11), Samples.Usage(), host: Samples.Host(), hostNetwork: Samples.HostNetwork(7000)));

        var host = await Sql.RowAsync(Db, "select leader_container_id, latest_container_id from hosts where host_id = @id", ("id", first.HostId));
        Assert.Equal([second.ContainerId, second.ContainerId], host);
        var part = await Sql.RowAsync(Db, "select container_id, (data ->> 'receiveBytesPerSecond')::float8 from host_parts where host_id = @id", ("id", first.HostId));
        Assert.Equal([second.ContainerId, 7000.0], part);
    }

    [Fact]
    public async Task Another_agent_takes_over_the_host_at_once_when_the_kept_one_stops()
    {
        var at = DateTimeOffset.UtcNow;
        var first = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        var second = await TestAgent.StartAsync(Db, TestAgent.NewIdentity(hostId: first.HostId), at.AddSeconds(-1));
        await first.WriteAsync(Samples.Tick(at, Samples.Usage(), host: Samples.Host()));
        await first.StopAsync(null, at.AddSeconds(0.5));

        await second.WriteAsync(Samples.Tick(at.AddSeconds(1), Samples.Usage(), host: Samples.Host()));

        Assert.Equal(second.ContainerId, await Sql.ScalarAsync<string>(Db, "select latest_container_id from hosts where host_id = @id", ("id", first.HostId)));
    }

    [Fact]
    public async Task An_older_tick_arriving_late_is_kept_as_history_but_not_as_the_hosts_latest()
    {
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-2));
        await agent.WriteAsync(Samples.Tick(at, Samples.Usage(), host: Samples.Host()));

        await agent.WriteAsync(Samples.Tick(at.AddSeconds(-1), Samples.Usage(), host: Samples.Host()));

        Assert.Equal(TestAgent.Microseconds(at).UtcDateTime, await Sql.ScalarAsync<DateTime>(Db, "select latest_ts from hosts where host_id = @id", ("id", agent.HostId)));
        Assert.Equal(2L, await Sql.ScalarAsync<long>(Db, "select count(*) from host_samples where host_id = @id", ("id", agent.HostId)));
    }

    [Fact]
    public async Task A_tick_sent_twice_is_stored_once()
    {
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        var tick = Samples.Tick(at, Samples.Usage(detail: Samples.Detail()), Samples.Processes(at), Samples.Host(),
            [new AgentEvent("process", "info", "nginx started")]);

        await agent.WriteAsync(tick);
        await agent.WriteAsync(tick);
        await agent.WriteAsync(tick with { Stopped = true, Exit = new ExitStatus(0, null, 0.1) });
        await agent.WriteAsync(tick with { Stopped = true, Exit = new ExitStatus(0, null, 0.1) });

        var counts = await Sql.RowAsync(Db, """
            select (select count(*) from container_samples where container_id = @id),
                   (select count(*) from process_samples where container_id = @id),
                   (select count(*) from host_samples where host_id = @host),
                   (select count(*) from events where container_id = @id)
            """, ("id", agent.ContainerId), ("host", agent.HostId));
        // Events: Started, the process event, and the exit.
        Assert.Equal([1L, 2L, 1L, 3L], counts);
    }

    [Fact]
    public async Task An_event_is_stored_at_the_time_of_its_tick()
    {
        var at = DateTimeOffset.UtcNow.AddSeconds(-30);
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        await agent.WriteAsync(Samples.Tick(at, Samples.Usage(), events: [new AgentEvent("process", "info", "nginx started")]));

        var page = await Fleet.GetEventsAsync(new EventFilter([agent.HostId], Hour, 10, agent.ContainerId, Kinds: ["process"]), Cancel);

        var e = Assert.Single(page.Events);
        Assert.Equal(("process", "info", "nginx started", agent.ContainerId), (e.Kind, e.Level, e.Message, e.ContainerId));
        Assert.Equal(TestAgent.Microseconds(at), e.Time);
    }

    [Fact]
    public async Task Each_write_notifies_the_dashboard_with_the_host()
    {
        var agent = await TestAgent.StartAsync(Db);
        await using var listener = await Db.OpenConnectionAsync(Cancel);
        string? payload = null;
        listener.Notification += (_, e) => payload = e.Payload;
        await using (var listen = new NpgsqlCommand($"listen {DatabaseSchema.NotifyChannel}", listener))
        {
            await listen.ExecuteNonQueryAsync(Cancel);
        }

        await agent.WriteAsync(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()));

        Assert.True(await listener.WaitAsync(TimeSpan.FromSeconds(5), Cancel));
        Assert.Equal(agent.HostId, payload);
    }

    [Theory]
    [InlineData(0, null, "info", "Exited with code 0")]
    [InlineData(137, null, "warning", "Exited with code 137")]
    [InlineData(null, 15, "warning", "Stopped by signal 15")]
    public async Task Stopping_records_the_exit_and_lets_go_of_the_host(int? code, int? signal, string level, string message)
    {
        var at = DateTimeOffset.UtcNow;
        var agent = await TestAgent.StartAsync(Db, at: at.AddSeconds(-1));
        await agent.WriteAsync(Samples.Tick(at, Samples.Usage(), host: Samples.Host()));

        await agent.StopAsync(new ExitStatus(code, signal, 1.5), at.AddSeconds(1));

        var host = (await Fleet.GetFleetAsync(Cancel)).Hosts.Single(h => h.HostId == agent.HostId);
        Assert.Null(host.LeaderContainerId);
        var container = host.Containers.Single();
        Assert.Equal((ContainerStatus.Stopped, code, signal, 1.5), (container.Status, container.ExitCode, container.ExitSignal, container.StopSeconds));
        var page = await Fleet.GetEventsAsync(new EventFilter([agent.HostId], Hour, 10, Kinds: ["lifecycle"]), Cancel);
        Assert.Equal((level, message), (page.Events[0].Level, page.Events[0].Message));
    }

    [Fact]
    public async Task Stopping_without_an_exit_status_says_stopped()
    {
        var agent = await TestAgent.StartAsync(Db);

        await agent.StopAsync(null);

        var page = await Fleet.GetEventsAsync(new EventFilter([agent.HostId], Hour, 10, Kinds: ["lifecycle"]), Cancel);
        Assert.Equal(("info", "Stopped"), (page.Events[0].Level, page.Events[0].Message));
    }
}
