using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Proto.Collector.Logs.V1;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Otlp;

// What any OTLP receiver gets from the agent: a stand-in for a collector or a vendor that keeps the raw requests.
public sealed class AgentRecordsTests : IAsyncLifetime
{
    private readonly ConcurrentQueue<(string Path, string Encoding, string Authorization, byte[] Body)> _requests = new();
    private WebApplication _receiver = null!;
    // How the stand-in answers the agent's capture poll: as any receiver that isn't a dashboard, unless a test says otherwise.
    private volatile int _pollStatus = StatusCodes.Status404NotFound;
    private volatile bool _pollNamesDashboard;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _receiver = builder.Build();
        _receiver.Run(async context =>
        {
            var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            // Kestrel reuses the headers once the request is done: the values are copied.
            _requests.Enqueue((context.Request.Path, context.Request.Headers.ContentEncoding.ToString(), context.Request.Headers.Authorization.ToString(), body.ToArray()));
            if (context.Request.Path.StartsWithSegments("/sounding"))
            {
                context.Response.StatusCode = _pollStatus;
                if (_pollNamesDashboard) context.Response.Headers["Sounding-Dashboard"] = "1";
                return;
            }

            context.Response.ContentType = "application/x-protobuf";
        });
        await _receiver.StartAsync(Cancel);
    }

    public async ValueTask DisposeAsync() => await _receiver.DisposeAsync();

    private Uri Root => new(_receiver.Urls.Single() + "/");

    [Fact]
    public async Task Ticks_and_events_go_as_log_records_of_the_agents_resource_with_its_headers()
    {
        using var agent = AgentSender.To(Root, more: ("SOUNDING_OTLP_HEADERS", "authorization=Bearer%20test-key"));
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage(), events: [new AgentEvent("oom", "error", "Out of memory: nginx was killed")])
            with { Agent = agent.Agent };
        agent.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Sounding.Agent").LogWarning("A diagnostic, not a record");

        agent.Reporter.Sampled(tick);
        Assert.True(await agent.SendAsync(tick));

        var (_, encoding, authorization, body) = Assert.Single(_requests, r => r.Path == "/v1/logs");
        Assert.Equal("gzip", encoding);
        Assert.Equal("Bearer test-key", authorization);
        var resource = Assert.Single(ExportLogsServiceRequest.Parser.ParseFrom(Gunzip(body)).ResourceLogs);
        var attributes = resource.Resource.Attributes.ToDictionary(a => a.Key, a => a.Value.StringValue);
        Assert.Equal("sounding-agent", attributes["service.name"]);
        Assert.Equal(agent.Agent.ContainerId, attributes["service.instance.id"]);
        Assert.Equal(agent.Agent.ContainerId, attributes["container.id"]);
        Assert.Equal(agent.Agent.Name, attributes["container.name"]);
        Assert.Equal(agent.Agent.HostId, attributes["host.id"]);
        Assert.True(attributes.ContainsKey("service.version"));

        var records = resource.ScopeLogs.SelectMany(s => s.LogRecords).ToList();
        Assert.Equal(2, records.Count);
        var e = Assert.Single(records, r => r.EventName == "sounding.event");
        Assert.Equal("Out of memory: nginx was killed", e.Body.StringValue);
        Assert.Equal(OpenTelemetry.Proto.Logs.V1.SeverityNumber.Error, e.SeverityNumber);
        Assert.Equal(["oom", "error"], e.Attributes.Where(a => a.Key.StartsWith("sounding.")).Select(a => a.Value.StringValue));
        var sent = Assert.Single(records, r => r.EventName == "sounding.tick");
        var json = Assert.Single(sent.Attributes, a => a.Key == "sounding.tick").Value.StringValue;
        Assert.Equal(tick.At, JsonSerializer.Deserialize(json, SoundingJson.Stored.TickRecord)!.At);
    }

    [Fact]
    public async Task The_figures_go_as_gauges()
    {
        using var agent = AgentSender.To(Root);
        await using var poll = await ToSomethingElseAsync(agent);
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage(memoryBytes: 300 * Samples.MiB)) with { Agent = agent.Agent };

        agent.Reporter.Sampled(tick);
        Assert.True(await agent.SendAsync(tick));

        var metrics = Encoding.UTF8.GetString(Gunzip(Assert.Single(_requests, r => r.Path == "/v1/metrics").Body));
        Assert.Contains("sounding.container.memory.usage", metrics);
        Assert.Contains("sounding.container.cpu.usage", metrics);
    }

    [Fact]
    public async Task Processes_that_left_the_samples_are_forgotten()
    {
        using var agent = AgentSender.To(Root);
        await using var poll = await ToSomethingElseAsync(agent);
        var now = DateTimeOffset.UtcNow;
        // Twice as many processes over time as a sample lists at most (100), the series the SDK keeps of each metric.
        TickRecord Tick(int second, string batch, int count) => Samples.Tick(now.AddSeconds(second), Samples.Usage(),
            processes: [.. Enumerable.Range(second * 1000, count).Select(pid => new ProcessUsage(pid, $"{batch}-{pid}", null, "root", 0.1, Samples.MiB, 1, null, null, null))])
            with { Agent = agent.Agent };

        foreach (var tick in new[] { Tick(0, "first-job", 100), Tick(1, "none", 0), Tick(2, "second-job", 100) })
        {
            agent.Reporter.Sampled(tick);
            Assert.True(await agent.SendAsync(tick));
        }

        var metrics = _requests.Where(r => r.Path == "/v1/metrics").Select(r => Encoding.UTF8.GetString(Gunzip(r.Body))).ToList();
        Assert.Equal(3, metrics.Count);
        Assert.Contains("first-job-99", metrics[0]);
        Assert.DoesNotContain("first-job-", metrics[2]);
        Assert.Contains("second-job-2099", metrics[2]);
        Assert.DoesNotContain("otel.metric.overflow", metrics[2]);
    }

    [Fact]
    public async Task No_gauges_go_before_the_destination_answers()
    {
        using var agent = AgentSender.To(Root);
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()) with { Agent = agent.Agent };

        agent.Reporter.Sampled(tick);
        Assert.True(await agent.SendAsync(tick));

        Assert.True(agent.Reporter.ToDashboard);
        Assert.DoesNotContain(_requests, r => r.Path == "/v1/metrics");
    }

    [Theory]
    // A dashboard answers a poll with no capture for it this way.
    [InlineData(StatusCodes.Status204NoContent, true)]
    [InlineData(StatusCodes.Status503ServiceUnavailable, true)]
    // A proxy in front of a dashboard that is down may answer this way.
    [InlineData(StatusCodes.Status503ServiceUnavailable, false)]
    [InlineData(StatusCodes.Status502BadGateway, false)]
    public async Task No_gauges_go_to_a_dashboard_or_while_the_answers_prove_nothing(int status, bool namesDashboard)
    {
        _pollStatus = status;
        _pollNamesDashboard = namesDashboard;
        using var agent = AgentSender.To(Root);
        await using var poll = await agent.PollCapturesAsync();
        // The channel polls again after each answer: by the second poll it has taken the first answer in.
        Assert.True(await Eventually.ValueAsync(() => Task.FromResult(_requests.Count(r => r.Path.StartsWith("/sounding"))), static n => n > 1) > 1);
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()) with { Agent = agent.Agent };

        agent.Reporter.Sampled(tick);
        Assert.True(await agent.SendAsync(tick));

        Assert.True(agent.Reporter.ToDashboard);
        Assert.DoesNotContain(_requests, r => r.Path == "/v1/metrics");
    }

    [Theory]
    // Such as a gateway's page for any path.
    [InlineData(StatusCodes.Status200OK)]
    [InlineData(StatusCodes.Status401Unauthorized)]
    [InlineData(StatusCodes.Status405MethodNotAllowed)]
    public async Task Any_other_answer_shows_the_destination_is_not_a_dashboard(int status)
    {
        _pollStatus = status;
        using var agent = AgentSender.To(Root);
        await using var poll = await ToSomethingElseAsync(agent);
        var tick = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()) with { Agent = agent.Agent };

        agent.Reporter.Sampled(tick);
        Assert.True(await agent.SendAsync(tick));

        Assert.Single(_requests, r => r.Path == "/v1/metrics");
        // Nor can it capture there: the channel asks again only once a minute.
        Assert.False(await Eventually.ValueAsync(() => Task.FromResult(poll.Channel.Available), static a => !a));
        Assert.Single(_requests, r => r.Path.StartsWith("/sounding"));
    }

    [Fact]
    public async Task The_gauges_reserve_little_memory()
    {
        using var agent = AgentSender.To(Root);
        await using var poll = await ToSomethingElseAsync(agent);
        agent.Reporter.Sampled(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage()) with { Agent = agent.Agent });

        // The gauges are made at the first flush, when the SDK reserves each one's series: 2,000 by default, 50 MB for
        // these gauges.
        var before = GC.GetAllocatedBytesForCurrentThread();
        agent.Reporter.FlushGauges();
        var reserved = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(reserved < 8 * Samples.MiB, $"{reserved / Samples.MiB} MB");
    }

    private static async Task<CapturePoll> ToSomethingElseAsync(AgentSender agent)
    {
        var poll = await agent.PollCapturesAsync();
        Assert.False(await Eventually.ValueAsync(() => Task.FromResult(agent.Reporter.ToDashboard), static d => !d));
        return poll;
    }

    private static byte[] Gunzip(byte[] body)
    {
        using var stream = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }
}
