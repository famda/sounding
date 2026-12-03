namespace Sounding.Agent.Reporting;

// Sends the buffered ticks, oldest first, a request per chunk. A tick leaves the buffer once the request that carried
// it got a 2xx; after a failure the rest wait for the next call.
public sealed class TickSender(TickBuffer buffer, OtlpReporter reporter, ILogger logger)
{
    // A backlog is sent this many ticks at a time, with a pause between, so that agents reconnecting together don't all
    // send their backlog at once.
    public const int Chunk = 60;
    private static readonly TimeSpan BacklogPause = TimeSpan.FromMilliseconds(200);

    private readonly SemaphoreSlim _sending = new(1, 1);
    private bool _waiting;

    public TickBuffer Buffer => buffer;

    // False when a request failed.
    public async Task<bool> SendAsync(CancellationToken cancellationToken)
    {
        await _sending.WaitAsync(cancellationToken);
        try
        {
            while (buffer.Peek(Chunk) is { Count: > 0 } ticks)
            {
                foreach (var (_, json) in ticks)
                {
                    reporter.Add(json);
                }

                // The SDK's flush blocks while the exporter sends, retrying within its timeout.
                if (!await Task.Run(reporter.Flush, CancellationToken.None))
                {
                    if (!_waiting)
                    {
                        logger.LogWarning("Keeping samples in memory until they can be sent");
                        _waiting = true;
                    }

                    return false;
                }

                buffer.Commit(ticks[^1].Sequence);
                if (_waiting)
                {
                    logger.LogInformation("Samples sent");
                    _waiting = false;
                }

                if (buffer.TakeDropped() is > 0 and var dropped)
                {
                    logger.LogWarning("{Count} samples were dropped: the destination was out of reach longer than the buffer holds", dropped);
                }

                if (ticks.Count < Chunk) break;
                await Task.Delay(BacklogPause, cancellationToken);
            }

            await Task.Run(reporter.FlushGauges, CancellationToken.None);
            return true;
        }
        finally
        {
            _sending.Release();
        }
    }
}
