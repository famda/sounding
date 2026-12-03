using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace Sounding.Agent.Tests;

public sealed class OtlpHttpTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sounding-tls-").FullName;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task The_headers_go_with_every_request()
    {
        var seen = new Respond(HttpStatusCode.OK);
        using var client = new HttpClient(Handler(Signal(headers: "authorization=Bearer%20abc,x-scope=sounding"), seen));

        using var _ = await client.GetAsync("http://collector:4318/v1/logs", Cancel);

        Assert.Equal(["Bearer abc"], seen.Last!.Headers.GetValues("authorization"));
        Assert.Equal(["sounding"], seen.Last.Headers.GetValues("x-scope"));
    }

    [Fact]
    public void The_certificates_are_read_from_PEM_files()
    {
        using var ca = Authority();
        using var client = Issued(ca, "agent");
        var caPath = Write("ca.pem", ca.ExportCertificatePem());
        var certificatePath = Write("client.pem", client.ExportCertificatePem());
        var keyPath = Write("client-key.pem", client.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());

        using var handler = (SocketsHttpHandler)OtlpHttp.Handler(Signal(certificate: caPath, clientCertificate: certificatePath, clientKey: keyPath))();

        var policy = handler.SslOptions.CertificateChainPolicy!;
        Assert.Equal(X509ChainTrustMode.CustomRootTrust, policy.TrustMode);
        Assert.Equal(ca.Thumbprint, Assert.Single(policy.CustomTrustStore).Thumbprint);
        var presented = Assert.Single(handler.SslOptions.ClientCertificates!.Cast<X509Certificate2>());
        Assert.Equal(client.Thumbprint, presented.Thumbprint);
        Assert.True(presented.HasPrivateKey);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, null, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, false)]
    [InlineData(HttpStatusCode.Unauthorized, null, false)]
    [InlineData(HttpStatusCode.OK, "0", true)]
    [InlineData(HttpStatusCode.OK, "14", false)]
    public async Task A_flush_counts_as_delivered_only_after_a_success(HttpStatusCode status, string? grpcStatus, bool delivered)
    {
        var watch = new ExportWatch("samples");
        using var client = new HttpClient(watch.Wrap(new Respond(status, grpcStatus)));
        var before = watch.Requests;

        using var _ = await client.GetAsync("http://collector:4318/v1/logs", Cancel);

        Assert.Equal(delivered, watch.DeliveredSince(before));
    }

    [Fact]
    public async Task Nothing_sent_is_not_delivered_and_a_failed_connection_is_not_either()
    {
        var watch = new ExportWatch("samples");
        using var client = new HttpClient(watch.Wrap(new Respond(new HttpRequestException("Connection refused"))));
        var before = watch.Requests;

        Assert.False(watch.DeliveredSince(before));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://collector:4318/v1/logs", Cancel));
        Assert.False(watch.DeliveredSince(before));
    }

    [Fact]
    public async Task Failing_and_recovering_are_logged_once_each()
    {
        var log = new Recorded();
        var respond = new Respond(HttpStatusCode.ServiceUnavailable);
        var watch = new ExportWatch("samples") { Logger = log };
        using var client = new HttpClient(watch.Wrap(respond));

        for (var i = 0; i < 3; i++) (await client.GetAsync("http://collector:4318/v1/logs", Cancel)).Dispose();
        respond.Status = HttpStatusCode.OK;
        for (var i = 0; i < 3; i++) (await client.GetAsync("http://collector:4318/v1/logs", Cancel)).Dispose();

        Assert.Equal(["Sending samples failed: 503 Service Unavailable", "Sending samples again"], log.Messages);
    }

    private static OtlpSignal Signal(string? headers = null, string? certificate = null, string? clientCertificate = null, string? clientKey = null) =>
        new(new Uri("https://collector:4318/v1/logs"), false, headers, certificate, clientCertificate, clientKey, true, TimeSpan.FromSeconds(10));

    // The handler the agent builds, sending to the given one instead of the network.
    private static HttpMessageHandler Handler(OtlpSignal signal, HttpMessageHandler network)
    {
        var handler = OtlpHttp.Handler(signal)();
        ((DelegatingHandler)handler).InnerHandler = network;
        return handler;
    }

    private string Write(string name, string pem)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, pem);
        return path;
    }

    private static X509Certificate2 Authority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Sounding test CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }

    private static X509Certificate2 Issued(X509Certificate2 ca, string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(50), [1, 2, 3, 4]);
        return certificate.CopyWithPrivateKey(key);
    }

    private sealed class Respond : HttpMessageHandler
    {
        private readonly string? _grpcStatus;
        private readonly Exception? _error;

        public Respond(HttpStatusCode status, string? grpcStatus = null) => (Status, _grpcStatus) = (status, grpcStatus);

        public Respond(Exception error) => _error = error;

        public HttpStatusCode Status { get; set; }
        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            if (_error is not null) throw _error;
            var response = new HttpResponseMessage(Status) { RequestMessage = request };
            if (_grpcStatus is not null) response.Headers.Add("grpc-status", _grpcStatus);
            return Task.FromResult(response);
        }
    }

    private sealed class Recorded : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
