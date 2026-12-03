using System.Threading.Channels;
using System.Diagnostics;
using Npgsql;
using Sounding.Dashboard.Otlp;

namespace Sounding.Dashboard.Live;

public sealed class FleetMonitor(
    NpgsqlDataSource dataSource,
    FleetRepository repository,
    Broadcaster<FleetView> broadcaster,
    FleetFreshness freshness,
    DatabaseState database,
    CaptureSignal captures,
    ILogger<FleetMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan FallbackRefresh = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(150);

    private readonly Channel<bool> _changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
    });

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(ListenAsync(stoppingToken), RefreshAsync(stoppingToken));

    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(stoppingToken);
                connection.Notification += (_, e) =>
                {
                    if (e.Channel == DatabaseSchema.CaptureChannel) captures.Pulse();
                    else _changed.Writer.TryWrite(true);
                };

                await using (var listen = new NpgsqlCommand($"listen {DatabaseSchema.NotifyChannel}; listen {DatabaseSchema.CaptureChannel}", connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                logger.LogInformation("Listening for resource samples");
                while (true)
                {
                    await connection.WaitAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Notification listener disconnected: {Message}. Retrying in {Delay}", ex.Message, ReconnectDelay);
                await Task.Delay(ReconnectDelay, stoppingToken);
            }
        }
    }

    private async Task RefreshAsync(CancellationToken stoppingToken)
    {
        await database.Ready.WaitAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                wait.CancelAfter(FallbackRefresh);
                try
                {
                    await _changed.Reader.ReadAsync(wait.Token);
                    await Task.Delay(Coalesce, stoppingToken);
                    _changed.Reader.TryRead(out _);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                }
            }

            try
            {
                var startedAt = Stopwatch.GetTimestamp();
                var fleet = await repository.GetFleetAsync(stoppingToken);
                broadcaster.Publish(new FleetView(fleet, startedAt));
                freshness.Refreshed(startedAt);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Fleet refresh failed: {Message}", ex.Message);
            }
        }
    }
}
