using Google.Protobuf;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using OpenTelemetry.Proto.Collector.Logs.V1;

namespace Sounding.Dashboard.Otlp;

// What agents (and collectors) reach on the OTLP port, 4318: OTLP/HTTP with protobuf bodies, and the agents' channel
// for packet captures. Nothing else is served there, and none of it on the dashboard's other ports.
public static class OtlpEndpoints
{
    public const int Port = 4318;
    public const string Protobuf = "application/x-protobuf";
    public const long MaxBodyBytes = 64L * 1024 * 1024;

    private const string RetryAfterSeconds = "5";
    private static readonly TimeSpan PollFor = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan PollRecheck = TimeSpan.FromSeconds(5);

    // The ports Kestrel listens on: the configured ones (ASPNETCORE_URLS or ASPNETCORE_HTTP_PORTS and _HTTPS_PORTS),
    // and the OTLP port.
    public static string Urls(IConfiguration configuration)
    {
        if (configuration[WebHostDefaults.ServerUrlsKey] is not { Length: > 0 } urls)
        {
            var ports = Ports(configuration["HTTP_PORTS"], "http").Concat(Ports(configuration["HTTPS_PORTS"], "https")).ToArray();
            urls = ports.Length > 0 ? string.Join(';', ports) : "http://localhost:5000";
        }

        return $"{urls};http://*:{Port}";

        static IEnumerable<string> Ports(string? ports, string scheme) =>
            (ports ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => $"{scheme}://*:{p}");
    }

    // By the port the connection came in on, not its Host header, which the client chooses.
    public static IApplicationBuilder UseOtlpPort(this IApplicationBuilder app) => app.Use(static (context, next) =>
    {
        var path = context.Request.Path;
        var sounding = path.StartsWithSegments("/sounding");
        if ((context.Connection.LocalPort == Port) == (path.StartsWithSegments("/v1") || sounding))
        {
            if (sounding) context.Response.Headers[CaptureOrder.DashboardHeader] = "1";
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    });

    public static IEndpointRouteBuilder MapOtlp(this IEndpointRouteBuilder app)
    {
        var otlp = app.MapGroup("").ExcludeFromDescription().WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes));
        otlp.MapPost("/v1/logs", LogsAsync);
        otlp.MapPost("/v1/metrics", MetricsAsync);
        otlp.MapGet("/sounding/captures/next", NextCaptureAsync);
        otlp.MapPut("/sounding/captures/{id:long}", UploadCaptureAsync);
        otlp.MapPost("/sounding/captures/{id:long}/failed", CaptureFailedAsync);
        return app;
    }

    private static async Task LogsAsync(HttpContext context, LogsIngest ingest, DatabaseState database, ILogger<LogsIngest> logger)
    {
        if (await ReadAsync(context) is not { } body) return;
        ExportLogsServiceRequest request;
        try
        {
            request = ExportLogsServiceRequest.Parser.ParseFrom(body.GetBuffer(), 0, (int)body.Length);
        }
        catch (InvalidProtocolBufferException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!database.Ready.IsCompleted)
        {
            Unavailable(context);
            return;
        }

        ExportLogsServiceResponse response;
        try
        {
            response = await ingest.IngestAsync(request, context.RequestAborted);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException && !context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning("Ticks not stored, the sender will retry: {Message}", ex.Message);
            Unavailable(context);
            return;
        }

        await WriteAsync(context, response);
    }

    // The gauges are for other tools: the tick records carry everything the dashboard stores.
    private static async Task MetricsAsync(HttpContext context)
    {
        if (await ReadAsync(context) is null) return;
        // An empty ExportMetricsServiceResponse: no partial success.
        context.Response.ContentType = Protobuf;
        context.Response.ContentLength = 0;
    }

    private static async Task<IResult> NextCaptureAsync(
        [FromQuery] string container, FleetRepository repository, CaptureSignal signal, IHostApplicationLifetime lifetime, HttpContext context)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var until = DateTimeOffset.UtcNow + PollFor;
        try
        {
            while (true)
            {
                // Taken before the claim, so a request made in between still wakes this poll.
                var next = signal.Next;
                if (await repository.ClaimCaptureAsync(container, stop.Token) is { } order)
                {
                    return TypedResults.Json(order, SoundingJson.Stored.CaptureOrder);
                }

                var left = until - DateTimeOffset.UtcNow;
                if (left <= TimeSpan.Zero) return TypedResults.NoContent();
                await Task.WhenAny(next, Task.Delay(left < PollRecheck ? left : PollRecheck, stop.Token));
                stop.Token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            return TypedResults.NoContent();
        }
    }

    private static async Task UploadCaptureAsync(long id, [FromQuery] string container, [FromQuery] int packets, FleetRepository repository, HttpContext context)
    {
        if (await ReadAsync(context, "application/vnd.tcpdump.pcap") is not { } body) return;
        context.Response.StatusCode = await repository.FinishCaptureAsync(id, container, body.GetBuffer().AsMemory(0, (int)body.Length), packets, context.RequestAborted)
            ? StatusCodes.Status204NoContent
            : StatusCodes.Status404NotFound;
    }

    private static async Task<IResult> CaptureFailedAsync(long id, [FromQuery] string container, FleetRepository repository, CancellationToken cancellationToken) =>
        await repository.FinishCaptureAsync(id, container, null, 0, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();

    // The body, or null once the response says why it can't be read.
    private static async Task<MemoryStream?> ReadAsync(HttpContext context, string contentType = Protobuf)
    {
        var request = context.Request;
        if (!MediaTypeIs(request.ContentType, contentType))
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return null;
        }

        // Sized by what the client claims only up to 1 MB: the claim costs it nothing.
        var body = new MemoryStream(request.ContentLength is > 0 and var length ? (int)Math.Min(length, 1024 * 1024) : 0);
        try
        {
            await request.Body.CopyToAsync(body, context.RequestAborted);
            return body;
        }
        catch (BadHttpRequestException ex)
        {
            context.Response.StatusCode = ex.StatusCode;
        }
        catch (InvalidOperationException)
        {
            // The decompressed body went past the limit.
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        }
        catch (InvalidDataException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }

        return null;
    }

    private static bool MediaTypeIs(string? contentType, string expected) =>
        Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var parsed)
        && parsed.MediaType.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static void Unavailable(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = RetryAfterSeconds;
    }

    private static async Task WriteAsync(HttpContext context, IMessage message)
    {
        context.Response.ContentType = Protobuf;
        var bytes = message.ToByteArray();
        context.Response.ContentLength = bytes.Length;
        await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
    }
}

// Wakes the agents' polls when a packet capture is requested: each then looks for one of its own.
public sealed class CaptureSignal
{
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Next => Volatile.Read(ref _next).Task;

    public void Pulse() => Interlocked.Exchange(ref _next, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
}
