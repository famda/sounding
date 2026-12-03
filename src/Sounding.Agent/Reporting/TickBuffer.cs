using System.Text.Json;

namespace Sounding.Agent.Reporting;

// One tick, ready to send. Once a newer tick replaces it, what is only shown as it is now (the process list unless
// kept for history, the network, the host's parts, the latest detail) is let go, and a tick still waiting to be sent
// is kept as its JSON.
public sealed class Tick(TickRecord record)
{
    private TickRecord? _record = record;
    private string? _json;

    public long Sequence { get; set; }

    // Strings count twice their length (UTF-16); the newest tick, not yet serialized, isn't counted.
    public long Size => _json is null ? 0 : 64 + 2L * _json.Length;

    public string Json => _json ??= Serialize(_record!);

    // Returns the change in Size.
    public long Release(bool buffered)
    {
        if (_record is not { } r) return 0;
        _record = null;
        if (!buffered)
        {
            _json = null;
            return 0;
        }

        var before = Size;
        _json = Serialize(r with
        {
            Processes = r.KeepProcesses ? r.Processes : null,
            Network = null,
            HostNetwork = null,
            HostGpu = null,
            HostDisks = null,
            Usage = r.Usage is { Detail: { } detail } usage ? usage with { Detail = ContainerDetailSplit.PerSample(detail) } : r.Usage,
        });
        return Size - before;
    }

    private static string Serialize(TickRecord record) => JsonSerializer.Serialize(record, SoundingJson.Stored.TickRecord);
}

// The ticks not yet sent, oldest first, bounded in count and memory: while the destination can't be reached the agent
// keeps sampling, and the oldest ticks go first when the bound is reached.
public sealed class TickBuffer(int capacity, long maxBytes)
{
    private readonly Lock _lock = new();
    private readonly LinkedList<Tick> _ticks = new();
    private long _bytes;
    private long _sequence;
    private Tick? _newest;
    private long _dropped;

    public int Count
    {
        get { lock (_lock) return _ticks.Count; }
    }

    public void Add(Tick tick)
    {
        lock (_lock)
        {
            if (_newest is { } previous)
            {
                _bytes += previous.Release(_ticks.Last?.Value == previous);
            }

            tick.Sequence = ++_sequence;
            _ticks.AddLast(tick);
            _newest = tick;
            while (_ticks.Count > 1 && (_ticks.Count > capacity || _bytes > maxBytes))
            {
                _bytes -= _ticks.First!.Value.Size;
                _ticks.RemoveFirst();
                _dropped++;
            }
        }
    }

    // The oldest ticks, up to max, as their sequence and JSON; nothing is removed until Commit.
    public List<(long Sequence, string Json)> Peek(int max)
    {
        lock (_lock)
        {
            var ticks = new List<(long, string)>(Math.Min(max, _ticks.Count));
            for (var node = _ticks.First; node is not null && ticks.Count < max; node = node.Next)
            {
                var before = node.Value.Size;
                ticks.Add((node.Value.Sequence, node.Value.Json));
                // The newest tick's JSON is counted once it's made.
                _bytes += node.Value.Size - before;
            }

            return ticks;
        }
    }

    // Removes the ticks sent, up to and including that sequence number.
    public void Commit(long sequence)
    {
        lock (_lock)
        {
            while (_ticks.First is { } first && first.Value.Sequence <= sequence)
            {
                _bytes -= first.Value.Size;
                _ticks.RemoveFirst();
            }
        }
    }

    // How many ticks were dropped to stay within the bound since the last call.
    public long TakeDropped()
    {
        lock (_lock)
        {
            var dropped = _dropped;
            _dropped = 0;
            return dropped;
        }
    }
}
