using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace Sounding.Agent.Reporting;

// The agent's HTTP connections to its destination. The OpenTelemetry SDK reads certificates only from OTEL_*, which
// the agent removes, and the agent supplies its HttpClient: so it loads them itself, once, at startup. The headers
// are added here too, the same for OTLP over HTTP or gRPC and for the capture channel.
public static class OtlpHttp
{
    public static Func<HttpMessageHandler> Handler(OtlpSignal signal)
    {
        X509Certificate2Collection? roots = null;
        if (signal.Certificate is { } ca)
        {
            roots = [];
            roots.ImportFromPemFile(ca);
        }

        var client = signal.ClientCertificate is { } certificate
            ? X509Certificate2.CreateFromPemFile(certificate, signal.ClientKey)
            : null;
        var headers = OtlpDestination.ParseHeaders(signal.Headers).ToArray();

        return () =>
        {
            var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None };
            if (roots is not null)
            {
                var policy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    RevocationMode = X509RevocationMode.NoCheck,
                };
                policy.CustomTrustStore.AddRange(roots);
                handler.SslOptions.CertificateChainPolicy = policy;
            }

            if (client is not null)
            {
                handler.SslOptions.ClientCertificates = [client];
            }

            return headers.Length == 0 ? handler : new Headers(headers, handler);
        };
    }

    private sealed class Headers(KeyValuePair<string, string>[] headers, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Add(request);
            return base.SendAsync(request, cancellationToken);
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Add(request);
            return base.Send(request, cancellationToken);
        }

        private void Add(HttpRequestMessage request)
        {
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }
    }
}

// Whether the last requests to a destination succeeded. The SDK reports a failed export only through its own event
// source, which the agent leaves out, so the agent watches the responses: it logs when they start failing and when
// they recover, and tells the reporter whether a flush was delivered.
public sealed class ExportWatch(string signal)
{
    public ILogger Logger { get; set; } = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private long _requests;
    private volatile bool _lastSucceeded = true;
    private int _failing;

    public long Requests => Interlocked.Read(ref _requests);

    // Whether requests were made since the given count, and the last of them succeeded.
    public bool DeliveredSince(long requests) => Requests > requests && _lastSucceeded;

    public HttpMessageHandler Wrap(HttpMessageHandler inner) => new Watching(this, inner);

    private void Report(bool succeeded, string outcome)
    {
        _lastSucceeded = succeeded;
        Interlocked.Increment(ref _requests);
        if (Interlocked.Exchange(ref _failing, succeeded ? 0 : 1) == (succeeded ? 1 : 0))
        {
            if (succeeded) Logger.LogInformation("Sending {Signal} again", signal);
            else Logger.LogWarning("Sending {Signal} failed: {Outcome}", signal, outcome);
        }
    }

    private sealed class Watching(ExportWatch watch, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                watch.Report(Succeeded(response), Describe(response));
                return response;
            }
            catch (Exception ex)
            {
                watch.Report(false, ex.InnerException?.Message ?? ex.Message);
                throw;
            }
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                var response = base.Send(request, cancellationToken);
                watch.Report(Succeeded(response), Describe(response));
                return response;
            }
            catch (Exception ex)
            {
                watch.Report(false, ex.InnerException?.Message ?? ex.Message);
                throw;
            }
        }

        // gRPC answers 200 even for an error; an error it reports at once comes as a grpc-status header.
        private static bool Succeeded(HttpResponseMessage response) =>
            response.IsSuccessStatusCode
            && (!response.Headers.TryGetValues("grpc-status", out var status) || status.FirstOrDefault() == "0");

        private static string Describe(HttpResponseMessage response) =>
            response.Headers.TryGetValues("grpc-message", out var message)
                ? $"gRPC: {message.FirstOrDefault()}"
                : $"{(int)response.StatusCode} {response.ReasonPhrase}";
    }
}
