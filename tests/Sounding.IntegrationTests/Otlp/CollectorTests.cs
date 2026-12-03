using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenTelemetry.Proto.Collector.Logs.V1;
using Sounding.Agent;
using Sounding.Agent.Identity;
using Sounding.Agent.Reporting;
using Sounding.Agent.Sampling;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Otlp;

// Agents sending through an OpenTelemetry Collector (the test stack's, tests/collector.yaml), set up as the
// documentation describes: everything to the dashboard, and the same data without the ticks to another tool, played
// here by a stand-in receiver on port 4319.
[Collection(OtlpPort.Name)]
public sealed class CollectorTests(DashboardServer dashboard) : IAsyncLifetime
{
    private static readonly string Collector = Environment.GetEnvironmentVariable("SOUNDING_TEST_COLLECTOR") ?? "collector";
    private readonly ConcurrentQueue<(string Path, byte[] Body)> _vendor = new();
    private WebApplication _receiver = null!;

    private NpgsqlDataSource Db => dashboard.Db;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static (string, string)[] Grpc =>
        [("OTEL_EXPORTER_OTLP_ENDPOINT", $"http://{Collector}:4317"), ("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc")];

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://0.0.0.0:4319");
        builder.Logging.ClearProviders();
        _receiver = builder.Build();
        _receiver.Run(async context =>
        {
            var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            _vendor.Enqueue((context.Request.Path, context.Request.Headers.ContentEncoding == "gzip" ? Gunzip(body.ToArray()) : body.ToArray()));
            context.Response.ContentType = "application/x-protobuf";
        });
        await _receiver.StartAsync(Cancel);
    }

    public async ValueTask DisposeAsync() => await _receiver.DisposeAsync();

    [Fact]
    public async Task The_dashboard_stores_the_ticks_and_the_other_tool_gets_the_events_and_gauges_without_them()
    {
        using var agent = AgentSender.To(new Uri($"http://{Collector}:4318/"));
        // The collector answers the capture poll with a 404: the agent learns its metrics don't go to the dashboard.
        await using var poll = await agent.PollCapturesAsync();
        Assert.False(await Eventually.ValueAsync(() => Task.FromResult(agent.Reporter.ToDashboard), static d => !d));
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage(), events: [new AgentEvent("oom", "error", "Out of memory")]) with { Agent = agent.Agent };

        agent.Reporter.Sampled(tick);
        Assert.True(await agent.SendAsync(tick));

        Assert.Equal(1L, await StoredAsync(agent.Agent));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from events where container_id = @c and kind = 'oom'", ("c", agent.Agent.ContainerId)));
        var records = await Eventually.ValueAsync(() => Task.FromResult(VendorRecords(agent.Agent)), r => r.Count > 0);
        Assert.Equal(["sounding.event"], records);
        Assert.True(await Eventually.ValueAsync(() => Task.FromResult(_vendor.Any(r =>
            r.Path == "/v1/metrics" && Encoding.UTF8.GetString(r.Body).Contains(agent.Agent.ContainerId))), got => got));
    }

    [Fact]
    public async Task An_agent_sending_over_gRPC_is_stored()
    {
        using var agent = AgentSender.With(null, Grpc);

        Assert.True(await agent.SendAsync(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage())));

        Assert.Equal(1L, await StoredAsync(agent.Agent));
    }

    [Fact]
    public async Task Through_a_collector_the_agent_asks_the_dashboard_at_SOUNDING_DASHBOARD_URL_for_captures()
    {
        var environment = Grpc.Append(("SOUNDING_DASHBOARD_URL", DashboardServer.Otlp.ToString())).ToArray();
        using var agent = AgentSender.With(null, environment);
        Assert.True(await agent.SendAsync(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage())));
        Assert.Equal(1L, await StoredAsync(agent.Agent));
        var identity = new HostIdentity(agent.Agent.HostId, agent.Agent.HostName, agent.Agent.HostNameSet, agent.Agent.ContainerId, agent.Agent.Name);
        // No net-meter here, so the capture fails: the agent reports that to the dashboard it polled.
        using var traffic = new TrafficSampler(Options.Create(new AgentOptions()), identity, NullLogger<TrafficSampler>.Instance);
        using var channel = new CaptureChannel(
            OtlpDestination.Resolve(name => environment.FirstOrDefault(v => v.Item1 == name).Item2), traffic, identity,
            agent.Reporter, NullLogger<CaptureChannel>.Instance);
        await channel.StartAsync(Cancel);

        var fleet = TestDatabase.Fleet(Db);
        await fleet.RequestCaptureAsync(agent.Agent.ContainerId, 5, Cancel);
        var status = await Eventually.ValueAsync(
            async () => (await fleet.GetCapturesAsync(agent.Agent.ContainerId, Cancel)).Single().Status, s => s == "failed");
        await channel.StopAsync(Cancel);

        Assert.True(channel.Available);
        Assert.False(agent.Reporter.ToDashboard);
        Assert.Equal("failed", status);
    }

    private Task<long> StoredAsync(TickAgent agent) => Eventually.ValueAsync(
        () => Sql.ScalarAsync<long>(Db, "select count(*) from container_samples where container_id = @c", ("c", agent.ContainerId)),
        count => count > 0);

    // The names of the log records the other tool got from this agent.
    private List<string> VendorRecords(TickAgent agent) =>
        _vendor.Where(r => r.Path == "/v1/logs")
            .SelectMany(r => ExportLogsServiceRequest.Parser.ParseFrom(r.Body).ResourceLogs)
            .Where(l => l.Resource.Attributes.Any(a => a.Key == "container.id" && a.Value.StringValue == agent.ContainerId))
            .SelectMany(l => l.ScopeLogs.SelectMany(s => s.LogRecords))
            .Select(r => r.EventName)
            .ToList();

    private static byte[] Gunzip(byte[] body)
    {
        using var stream = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }
}
