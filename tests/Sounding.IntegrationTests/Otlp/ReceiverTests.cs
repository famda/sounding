using System.Net;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Otlp;

// The agent's exporter against the dashboard's OTLP port, and requests no agent sends.
[Collection(OtlpPort.Name)]
public sealed class ReceiverTests(DashboardServer dashboard)
{
    private NpgsqlDataSource Db => dashboard.Db;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static Uri Logs => new(DashboardServer.Otlp, "v1/logs");

    [Fact]
    public async Task A_tick_the_agent_sends_is_stored()
    {
        using var agent = AgentSender.To(DashboardServer.Otlp);
        var at = DateTimeOffset.UtcNow;

        Assert.True(await agent.SendAsync(
            Samples.Tick(at.AddSeconds(-1)),
            Samples.Tick(at, Samples.Usage(), Samples.Processes(at), Samples.Host(), [new AgentEvent("oom", "error", "Out of memory")])));

        Assert.Equal(0, agent.Buffer.Count);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from container_samples where container_id = @c", ("c", agent.Agent.ContainerId)));
        Assert.Equal(2L, await Sql.ScalarAsync<long>(Db, "select count(*) from process_samples where container_id = @c", ("c", agent.Agent.ContainerId)));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from host_samples where host_id = @h", ("h", agent.Agent.HostId)));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from events where container_id = @c and kind = 'oom'", ("c", agent.Agent.ContainerId)));
        Assert.True(await Sql.ScalarAsync<bool>(Db, "select can_capture from containers where container_id = @c", ("c", agent.Agent.ContainerId)));
    }

    [Fact]
    public async Task A_tick_sent_twice_is_stored_once()
    {
        using var agent = AgentSender.To(DashboardServer.Otlp);
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage(), events: [new AgentEvent("memory", "warning", "Reached its memory limit")]);

        Assert.True(await agent.SendAsync(tick));
        Assert.True(await agent.SendAsync(tick));

        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from container_samples where container_id = @c", ("c", agent.Agent.ContainerId)));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from events where container_id = @c and kind = 'memory'", ("c", agent.Agent.ContainerId)));
    }

    [Fact]
    public async Task A_stopped_container_is_reported_by_its_last_tick()
    {
        using var agent = AgentSender.To(DashboardServer.Otlp);
        var at = DateTimeOffset.UtcNow;

        Assert.True(await agent.SendAsync(Samples.Tick(at, Samples.Usage()), Samples.Tick(at.AddSeconds(1)) with { Stopped = true, Exit = new ExitStatus(3, null, 0.5) }));

        var row = await Sql.RowAsync(Db, "select stopped_at is not null, exit_code from containers where container_id = @c", ("c", agent.Agent.ContainerId));
        Assert.Equal([true, 3], row);
    }

    [Fact]
    public async Task Ticks_outside_the_stored_window_are_rejected_and_not_sent_again()
    {
        using var agent = AgentSender.To(DashboardServer.Otlp);
        var now = DateTimeOffset.UtcNow;
        var late = Samples.Tick(now.AddDays(-2), Samples.Usage()) with { Agent = agent.Agent };
        var early = Samples.Tick(now.AddMinutes(5), Samples.Usage()) with { Agent = agent.Agent };

        using var response = await dashboard.Client.PostAsync(Logs, OtlpRequests.Protobuf(
            OtlpRequests.Logs("sounding-agent", OtlpRequests.Json(late), OtlpRequests.Json(early))), Cancel);
        var answer = await OtlpRequests.ReadAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, answer.PartialSuccess.RejectedLogRecords);
        Assert.Contains("clock", answer.PartialSuccess.ErrorMessage);
        Assert.True(await agent.SendAsync(late));
        Assert.Equal(0, agent.Buffer.Count);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Db, "select count(*) from containers where container_id = @c", ("c", agent.Agent.ContainerId)));
    }

    [Fact]
    public async Task Records_from_other_services_are_dropped()
    {
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()) with { Agent = TestAgent.NewIdentity() };

        using var response = await dashboard.Client.PostAsync(Logs, OtlpRequests.Protobuf(OtlpRequests.Logs("checkout", OtlpRequests.Json(tick))), Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await OtlpRequests.ReadAsync(response)).PartialSuccess);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Db, "select count(*) from containers where container_id = @c", ("c", tick.Agent.ContainerId)));
    }

    [Fact]
    public async Task A_tick_that_cannot_be_read_is_rejected()
    {
        using var response = await dashboard.Client.PostAsync(Logs, OtlpRequests.Protobuf(OtlpRequests.Logs("sounding-agent", "{\"at\":", "{}")), Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await OtlpRequests.ReadAsync(response)).PartialSuccess.RejectedLogRecords);
    }

    [Fact]
    public async Task Fields_a_newer_agent_adds_are_ignored()
    {
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()) with { Agent = TestAgent.NewIdentity() };
        var json = OtlpRequests.Json(tick).Insert(1, "\"addedLater\":{\"x\":1},");

        using var response = await dashboard.Client.PostAsync(Logs, OtlpRequests.Protobuf(OtlpRequests.Logs("sounding-agent", json), gzip: true), Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from container_samples where container_id = @c", ("c", tick.Agent.ContainerId)));
    }

    [Fact]
    public async Task Bodies_that_are_not_OTLP_protobuf_are_refused()
    {
        using var json = await dashboard.Client.PostAsync(Logs, OtlpRequests.Content("{}"u8.ToArray(), "application/json"), Cancel);
        using var broken = await dashboard.Client.PostAsync(Logs, OtlpRequests.Content([0xff, 0xff, 0xff], "application/x-protobuf"), Cancel);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, json.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
    }

    [Fact]
    public async Task A_body_over_64_MB_is_refused_compressed_or_not()
    {
        var body = new byte[65 * Samples.MiB];

        // Refused from its length, before it is sent: Kestrel answers and closes rather than read 65 MB.
        using var request = new HttpRequestMessage(HttpMethod.Post, Logs) { Content = OtlpRequests.Content(body, "application/x-protobuf") };
        request.Headers.ExpectContinue = true;
        using var plain = await dashboard.Client.SendAsync(request, Cancel);
        using var compressed = await dashboard.Client.PostAsync(Logs, OtlpRequests.Content(body, "application/x-protobuf", gzip: true), Cancel);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, plain.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, compressed.StatusCode);
    }

    [Fact]
    public async Task Gauges_are_accepted_and_traces_are_not_received()
    {
        using var metrics = await dashboard.Client.PostAsync(new Uri(DashboardServer.Otlp, "v1/metrics"), OtlpRequests.Content([], "application/x-protobuf"), Cancel);
        using var traces = await dashboard.Client.PostAsync(new Uri(DashboardServer.Otlp, "v1/traces"), OtlpRequests.Content([], "application/x-protobuf"), Cancel);

        Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);
        Assert.Empty(await metrics.Content.ReadAsByteArrayAsync(Cancel));
        Assert.Equal(HttpStatusCode.NotFound, traces.StatusCode);
    }

    [Fact]
    public async Task The_OTLP_port_and_the_dashboard_port_serve_only_their_own_routes()
    {
        var empty = OtlpRequests.Protobuf(OtlpRequests.Logs("sounding-agent"));
        using var uiOnOtlp = await dashboard.Client.GetAsync(new Uri(DashboardServer.Otlp, "healthz"), Cancel);
        using var apiOnOtlp = await dashboard.Client.GetAsync(new Uri(DashboardServer.Otlp, "api/v1/fleet"), Cancel);
        using var otlpOnUi = await dashboard.Client.PostAsync(new Uri(dashboard.Ui, "v1/logs"), empty, Cancel);
        using var spoofed = new HttpRequestMessage(HttpMethod.Post, new Uri(dashboard.Ui, "v1/logs"))
        {
            Content = OtlpRequests.Protobuf(OtlpRequests.Logs("sounding-agent")),
            Headers = { Host = $"127.0.0.1:{Sounding.Dashboard.Otlp.OtlpEndpoints.Port}" },
        };
        using var spoofedResponse = await dashboard.Client.SendAsync(spoofed, Cancel);
        using var ui = await dashboard.Client.GetAsync(new Uri(dashboard.Ui, "healthz"), Cancel);

        Assert.Equal(HttpStatusCode.NotFound, uiOnOtlp.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, apiOnOtlp.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otlpOnUi.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, spoofedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
    }

    [Fact]
    public async Task While_the_database_fails_the_agent_keeps_its_ticks_and_sends_them_once_it_recovers()
    {
        using var agent = AgentSender.To(DashboardServer.Otlp);
        var at = DateTimeOffset.UtcNow;
        await Sql.ExecuteAsync(Db, "alter table hosts rename to hosts_away");
        try
        {
            Assert.False(await agent.SendAsync(Samples.Tick(at, Samples.Usage()), Samples.Tick(at.AddSeconds(1), Samples.Usage())));
            Assert.Equal(2, agent.Buffer.Count);
        }
        finally
        {
            await Sql.ExecuteAsync(Db, "alter table hosts_away rename to hosts");
        }

        Assert.True(await agent.SendAsync(Samples.Tick(at.AddSeconds(2), Samples.Usage())));

        Assert.Equal(0, agent.Buffer.Count);
        Assert.Equal(3L, await Sql.ScalarAsync<long>(Db, "select count(*) from container_samples where container_id = @c", ("c", agent.Agent.ContainerId)));
    }

    [Fact]
    public async Task A_database_error_answers_503_with_retry_after()
    {
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()) with { Agent = TestAgent.NewIdentity() };
        await Sql.ExecuteAsync(Db, "alter table hosts rename to hosts_away");
        try
        {
            using var response = await dashboard.Client.PostAsync(Logs, OtlpRequests.Protobuf(OtlpRequests.Logs("sounding-agent", OtlpRequests.Json(tick))), Cancel);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.NotNull(response.Headers.RetryAfter);
        }
        finally
        {
            await Sql.ExecuteAsync(Db, "alter table hosts_away rename to hosts");
        }
    }
}
