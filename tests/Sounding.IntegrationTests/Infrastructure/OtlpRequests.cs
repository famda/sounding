using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Logs.V1;
using OpenTelemetry.Proto.Resource.V1;

namespace Sounding.IntegrationTests.Infrastructure;

// OTLP requests made by hand, for what an agent's exporter never sends: other services' records, broken bodies.
public static class OtlpRequests
{
    public static string Json(TickRecord tick) => JsonSerializer.Serialize(tick, SoundingJson.Stored.TickRecord);

    public static ExportLogsServiceRequest Logs(string service, params string[] tickJson)
    {
        var scope = new ScopeLogs();
        foreach (var json in tickJson)
        {
            scope.LogRecords.Add(new LogRecord
            {
                EventName = "sounding.tick",
                Body = new AnyValue { StringValue = "Sounding tick" },
                Attributes = { new KeyValue { Key = "sounding.tick", Value = new AnyValue { StringValue = json } } },
            });
        }

        return new ExportLogsServiceRequest
        {
            ResourceLogs =
            {
                new ResourceLogs
                {
                    Resource = new Resource { Attributes = { new KeyValue { Key = "service.name", Value = new AnyValue { StringValue = service } } } },
                    ScopeLogs = { scope },
                },
            },
        };
    }

    public static HttpContent Protobuf(IMessage message, bool gzip = false) => Content(message.ToByteArray(), "application/x-protobuf", gzip);

    public static HttpContent Content(byte[] body, string contentType, bool gzip = false)
    {
        if (gzip)
        {
            var compressed = new MemoryStream();
            using (var stream = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                stream.Write(body);
            }

            body = compressed.ToArray();
        }

        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        if (gzip) content.Headers.ContentEncoding.Add("gzip");
        return content;
    }

    public static async Task<ExportLogsServiceResponse> ReadAsync(HttpResponseMessage response) =>
        ExportLogsServiceResponse.Parser.ParseFrom(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
}
