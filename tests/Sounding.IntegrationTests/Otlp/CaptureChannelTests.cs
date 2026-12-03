using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sounding.Agent.Reporting;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Otlp;

// Packet captures through the OTLP port: the agent's long poll, the upload, and what the dashboard shows of them.
[Collection(OtlpPort.Name)]
public sealed class CaptureChannelTests(DashboardServer dashboard)
{
    private NpgsqlDataSource Db => dashboard.Db;
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_agents_poll_gets_the_requested_capture_and_its_upload_is_the_file_to_download()
    {
        var agent = await RegisteredAsync();
        var fleet = TestDatabase.Fleet(Db);
        var id = (await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel))!.Value;

        using var poll = await dashboard.Client.GetAsync(Next(agent), Cancel);
        var order = await poll.Content.ReadFromJsonAsync(SoundingJson.Stored.CaptureOrder, Cancel);
        byte[] file = [0xd4, 0xc3, 0xb2, 0xa1, 1, 2, 3];
        using var upload = await dashboard.Client.PutAsync(
            new Uri(DashboardServer.Otlp, $"sounding/captures/{id}?container={agent.ContainerId}&packets=3"),
            OtlpRequests.Content(file, "application/vnd.tcpdump.pcap"), Cancel);

        Assert.Equal(new CaptureOrder(id, 10), order);
        Assert.Equal(HttpStatusCode.NoContent, upload.StatusCode);
        var capture = Assert.Single(await fleet.GetCapturesAsync(agent.ContainerId, Cancel));
        Assert.Equal(("done", (int?)3, (long?)file.Length), (capture.Status, capture.Packets, capture.Bytes));
        Assert.Equal(file, (await fleet.GetCaptureFileAsync(id, Cancel))?.Data);
    }

    [Fact]
    public async Task A_waiting_poll_wakes_as_soon_as_a_capture_is_requested()
    {
        var agent = await RegisteredAsync();
        var waiting = dashboard.Client.GetAsync(Next(agent), Cancel);
        await Task.Delay(500, Cancel);
        var asked = Stopwatch.StartNew();

        var id = await TestDatabase.Fleet(Db).RequestCaptureAsync(agent.ContainerId, 5, Cancel);
        using var poll = await waiting;

        // Without the notification, the poll would find it only at its 5 s recheck.
        Assert.True(asked.Elapsed < TimeSpan.FromSeconds(4), $"Woke after {asked.Elapsed}");
        Assert.Equal(new CaptureOrder(id!.Value, 5), await poll.Content.ReadFromJsonAsync(SoundingJson.Stored.CaptureOrder, Cancel));
    }

    [Fact]
    public async Task A_capture_the_agent_could_not_take_has_no_file()
    {
        var agent = await RegisteredAsync();
        var fleet = TestDatabase.Fleet(Db);
        var id = (await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel))!.Value;
        using var poll = await dashboard.Client.GetAsync(Next(agent), Cancel);

        using var failed = await dashboard.Client.PostAsync(
            new Uri(DashboardServer.Otlp, $"sounding/captures/{id}/failed?container={agent.ContainerId}"), null, Cancel);

        Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);
        Assert.Equal("failed", Assert.Single(await fleet.GetCapturesAsync(agent.ContainerId, Cancel)).Status);
        Assert.Null(await fleet.GetCaptureFileAsync(id, Cancel));
    }

    [Fact]
    public async Task Only_the_container_asked_can_upload_its_capture()
    {
        var agent = await RegisteredAsync();
        var fleet = TestDatabase.Fleet(Db);
        var id = (await fleet.RequestCaptureAsync(agent.ContainerId, 10, Cancel))!.Value;
        using var poll = await dashboard.Client.GetAsync(Next(agent), Cancel);

        using var upload = await dashboard.Client.PutAsync(
            new Uri(DashboardServer.Otlp, $"sounding/captures/{id}?container=someone-else&packets=1"),
            OtlpRequests.Content([1], "application/vnd.tcpdump.pcap"), Cancel);

        Assert.Equal(HttpStatusCode.NotFound, upload.StatusCode);
        Assert.Equal("running", Assert.Single(await fleet.GetCapturesAsync(agent.ContainerId, Cancel)).Status);
    }

    [Fact]
    public async Task A_container_whose_agent_cannot_capture_is_not_asked()
    {
        var agent = await RegisteredAsync(canCapture: false);
        var api = new Uri(dashboard.Ui, $"api/v1/containers/{agent.ContainerId}/captures");

        using var response = await Eventually.ResponseAsync(
            () => dashboard.Client.PostAsJsonAsync(api, new { seconds = 10 }, Cancel),
            r => r.StatusCode != HttpStatusCode.NotFound && r.StatusCode != HttpStatusCode.ServiceUnavailable);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("cannot capture packets", await response.Content.ReadAsStringAsync(Cancel));
        Assert.Empty(await TestDatabase.Fleet(Db).GetCapturesAsync(agent.ContainerId, Cancel));
    }

    [Fact]
    public async Task An_agent_sending_straight_to_the_dashboard_sends_it_no_gauges()
    {
        using var agent = AgentSender.To(DashboardServer.Otlp, TestAgent.NewIdentity() with { CanCapture = true });
        var gauges = agent.Services.GetRequiredService<OtlpWatches>().Metrics;
        var first = Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage());
        agent.Reporter.Sampled(first);
        Assert.True(await agent.SendAsync(first));
        // A capture answers the long poll at once: the agent hears from its destination, a dashboard.
        await TestDatabase.Fleet(Db).RequestCaptureAsync(agent.Agent.ContainerId, 5, Cancel);
        await using (var poll = await agent.PollCapturesAsync())
        {
            // A container whose packets can't be captured fails the order: the agent has had the dashboard's answer.
            var captures = await Eventually.ValueAsync(() => TestDatabase.Fleet(Db).GetCapturesAsync(agent.Agent.ContainerId, Cancel),
                static c => c.Any(x => x.Status == "failed"));
            Assert.Equal("failed", Assert.Single(captures).Status);
        }

        var second = Samples.Tick(DateTimeOffset.UtcNow.AddSeconds(1), Samples.Usage());
        agent.Reporter.Sampled(second);
        Assert.True(await agent.SendAsync(second));

        Assert.True(agent.Reporter.ToDashboard);
        Assert.Equal(0, gauges.Requests);
    }

    private async Task<TickAgent> RegisteredAsync(bool canCapture = true)
    {
        using var agent = AgentSender.To(DashboardServer.Otlp, TestAgent.NewIdentity() with { CanCapture = canCapture });
        Assert.True(await agent.SendAsync(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage())));
        return agent.Agent;
    }

    private static Uri Next(TickAgent agent) => new(DashboardServer.Otlp, $"sounding/captures/next?container={agent.ContainerId}");
}
