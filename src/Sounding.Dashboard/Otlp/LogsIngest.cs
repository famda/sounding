using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Resource.V1;

namespace Sounding.Dashboard.Otlp;

// Stores the tick records of an OTLP logs request. Everything else is dropped: the agents' readable events (each tick
// carries them), and whatever else a collector sends along, such as the applications' own logs.
public sealed class LogsIngest(TickWriter writer, IOptions<DashboardOptions> options, ILogger<LogsIngest> logger)
{
    public const string Service = "sounding-agent";
    public const string TickEvent = "sounding.tick";
    public const string TickAttribute = "sounding.tick";

    // A tick from further ahead would land in no partition: the agent's clock is wrong.
    private static readonly TimeSpan Ahead = TimeSpan.FromMinutes(1);

    private readonly TimeSpan _retention = TimeSpan.FromHours(options.Value.RetentionHours);

    public async Task<ExportLogsServiceResponse> IngestAsync(ExportLogsServiceRequest request, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var ticks = new List<TickRecord>();
        long rejected = 0;
        string? reason = null;
        foreach (var resource in request.ResourceLogs)
        {
            if (!FromAgent(resource.Resource)) continue;
            foreach (var scope in resource.ScopeLogs)
            {
                foreach (var record in scope.LogRecords)
                {
                    if (record.EventName != TickEvent) continue;
                    if (Read(record.Attributes) is not { } tick)
                    {
                        rejected++;
                        reason ??= "A tick record without a readable sounding.tick attribute was not stored.";
                    }
                    else if (tick.At < now - _retention || tick.At > now + Ahead)
                    {
                        rejected++;
                        reason ??= $"Ticks timed outside the stored window ({_retention.TotalHours:0} h back to 1 min ahead) were not stored: check the agent's clock.";
                    }
                    else
                    {
                        ticks.Add(tick);
                    }
                }
            }
        }

        if (ticks.Count > 0 && await WriteAsync(ticks, cancellationToken) is > 0 and var refused)
        {
            rejected += refused;
            reason ??= "The database refused some ticks.";
        }

        var response = new ExportLogsServiceResponse();
        if (rejected > 0)
        {
            response.PartialSuccess = new ExportLogsPartialSuccess { RejectedLogRecords = rejected, ErrorMessage = reason };
        }

        return response;
    }

    // Returns how many ticks the database refused. Refused data would be refused again: it's reported, not retried.
    private async Task<int> WriteAsync(List<TickRecord> ticks, CancellationToken cancellationToken)
    {
        try
        {
            await WriteRetryingAsync(ticks, cancellationToken);
            return 0;
        }
        catch (PostgresException ex) when (IsDataError(ex) && ticks.Count > 1)
        {
            // One bad tick keeps none of the others out.
            var refused = 0;
            foreach (var tick in ticks)
            {
                try
                {
                    await WriteRetryingAsync([tick], cancellationToken);
                }
                catch (PostgresException one) when (IsDataError(one))
                {
                    Refused(tick, one);
                    refused++;
                }
            }

            return refused;
        }
        catch (PostgresException ex) when (IsDataError(ex))
        {
            Refused(ticks[0], ex);
            return 1;
        }
    }

    // Agents of one host write its rows at the same time: a deadlock between them is tried once more.
    private async Task WriteRetryingAsync(IReadOnlyList<TickRecord> ticks, CancellationToken cancellationToken)
    {
        try
        {
            await writer.WriteAsync(ticks, cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
        {
            await writer.WriteAsync(ticks, cancellationToken);
        }
    }

    private void Refused(TickRecord tick, PostgresException ex) =>
        logger.LogWarning("The database refused a tick from container {ContainerId}: {Message}", tick.Agent.ContainerId, ex.MessageText);

    private static bool IsDataError(PostgresException ex) =>
        ex.SqlState.StartsWith("22", StringComparison.Ordinal) || ex.SqlState.StartsWith("23", StringComparison.Ordinal);

    private static bool FromAgent(Resource? resource)
    {
        foreach (var attribute in resource?.Attributes ?? [])
        {
            if (attribute.Key == "service.name") return attribute.Value?.StringValue == Service;
        }

        return false;
    }

    private static TickRecord? Read(IEnumerable<KeyValue> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.Key != TickAttribute) continue;
            try
            {
                return attribute.Value is { ValueCase: AnyValue.ValueOneofCase.StringValue } value
                       && JsonSerializer.Deserialize(value.StringValue, SoundingJson.Stored.TickRecord) is { Agent: { ContainerId.Length: > 0, HostId.Length: > 0, HostName: not null, Name: not null } } tick
                    ? tick
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }
}
