using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Sounding.Agent.Reporting;

// Packet captures the dashboard asks for. OTLP carries nothing back to the agent, so the agent long-polls the dashboard
// for them and uploads each file there, with the same headers and certificates as its data.
public sealed class CaptureChannel(
    OtlpDestination destination, TrafficSampler traffic, HostIdentity identity, OtlpReporter reporter, ILogger<CaptureChannel> logger) : BackgroundService
{
    // A capture net-meter hasn't finished this long after its end fails.
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan NotDashboardRetry = TimeSpan.FromMinutes(1);

    private readonly string _container = Uri.EscapeDataString(identity.ContainerId);
    private volatile bool _reachable = destination.Dashboard is not null;
    private string? _failing;

    // Whether the dashboard can ask this container for a capture.
    public bool Available => _reachable;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (destination.Dashboard is not { } dashboard)
        {
            logger.LogInformation("Packet capture is off: set SOUNDING_DASHBOARD_URL to the dashboard to capture through a collector");
            return;
        }

        // The dashboard holds a poll for up to 25 s.
        using var http = new HttpClient(OtlpHttp.Handler(destination.Logs)()) { BaseAddress = dashboard, Timeout = TimeSpan.FromSeconds(60) };
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var response = await http.GetAsync($"sounding/captures/next?container={_container}", stoppingToken);
                // The dashboard names itself on every answer. A server error without the name may be a proxy in front of
                // a dashboard that is down, so it proves nothing.
                var fromDashboard = response.Headers.Contains(CaptureOrder.DashboardHeader);
                var answered = fromDashboard || (int)response.StatusCode < 500;
                if (answered) reporter.ToDashboard = fromDashboard && destination.MetricsToDashboard;

                if (answered && !fromDashboard)
                {
                    if (_reachable)
                    {
                        logger.LogWarning(
                            "{Dashboard} isn't a Sounding dashboard, so this container can't capture packets: set SOUNDING_DASHBOARD_URL to the dashboard's OTLP port",
                            dashboard);
                    }

                    _reachable = false;
                    await Task.Delay(NotDashboardRetry, stoppingToken);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                _reachable = true;
                if (_failing is not null)
                {
                    logger.LogInformation("Reaching the dashboard for packet captures again");
                    _failing = null;
                }

                if (response.StatusCode == HttpStatusCode.OK
                    && await response.Content.ReadFromJsonAsync(SoundingJson.Stored.CaptureOrder, stoppingToken) is { } order)
                {
                    await CaptureAsync(http, order, stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                var reason = ex.InnerException?.Message ?? ex.Message;
                if (reason != _failing)
                {
                    logger.LogWarning("Can't reach the dashboard for packet captures: {Reason}", reason);
                    _failing = reason;
                }

                await Task.Delay(Retry, stoppingToken);
            }
        }
    }

    private async Task CaptureAsync(HttpClient http, CaptureOrder order, CancellationToken cancellationToken)
    {
        traffic.StartCapture(order.Seconds);
        if (!traffic.Capturing)
        {
            logger.LogWarning("Capture {Id} failed: packet capture is off", order.Id);
            await FailedAsync(http, order, cancellationToken);
            return;
        }

        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(order.Seconds) + Grace;
        PacketCapture? done;
        while ((done = traffic.TakeCapture()) is null && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(250, cancellationToken);
        }

        if (done is null)
        {
            traffic.CancelCapture();
            logger.LogWarning("Capture {Id} failed: it didn't finish", order.Id);
            await FailedAsync(http, order, cancellationToken);
            return;
        }

        using var content = new ReadOnlyMemoryContent(done.Data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.tcpdump.pcap");
        using var response = await http.PutAsync(
            $"sounding/captures/{order.Id}?container={_container}&packets={done.Packets}", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private async Task FailedAsync(HttpClient http, CaptureOrder order, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync($"sounding/captures/{order.Id}/failed?container={_container}", null, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
