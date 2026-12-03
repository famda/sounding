using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Otlp;

// The agent against a receiver of its own CA that requires a client certificate, as a collector with mutual TLS does:
// the certificates are the PEM files SOUNDING_OTLP_CERTIFICATE, _CLIENT_CERTIFICATE and _CLIENT_KEY name.
public sealed class MutualTlsTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sounding-mtls-").FullName;
    private readonly X509Certificate2 _ca = Authority();
    private WebApplication _receiver = null!;
    private string? _presented;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        using var issued = Issued(_ca, "receiver", server: true);
        var server = X509CertificateLoader.LoadPkcs12(issued.Export(X509ContentType.Pfx), null);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(new HttpsConnectionAdapterOptions
        {
            ServerCertificate = server,
            ClientCertificateMode = ClientCertificateMode.RequireCertificate,
            ClientCertificateValidation = (certificate, _, _) => Trusted(certificate),
        })));
        _receiver = builder.Build();
        _receiver.Run(async context =>
        {
            _presented = context.Connection.ClientCertificate?.Subject;
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            context.Response.ContentType = "application/x-protobuf";
        });
        await _receiver.StartAsync(Cancel);
    }

    public async ValueTask DisposeAsync()
    {
        await _receiver.DisposeAsync();
        _ca.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private string Endpoint => _receiver.Urls.Single();

    [Fact]
    public async Task The_agent_trusts_the_receivers_CA_and_presents_its_client_certificate()
    {
        using var client = Issued(_ca, "agent", server: false);

        using var agent = AgentSender.With(null,
            ("SOUNDING_OTLP_ENDPOINT", Endpoint),
            ("SOUNDING_OTLP_CERTIFICATE", Write("ca.pem", _ca.ExportCertificatePem())),
            ("SOUNDING_OTLP_CLIENT_CERTIFICATE", Write("agent.pem", client.ExportCertificatePem())),
            ("SOUNDING_OTLP_CLIENT_KEY", Write("agent-key.pem", client.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem())));

        Assert.True(await agent.SendAsync(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage())));
        Assert.Equal("CN=agent", _presented);
    }

    [Fact]
    public async Task Without_a_client_certificate_nothing_is_delivered_and_the_ticks_stay()
    {
        using var agent = AgentSender.With(null,
            ("SOUNDING_OTLP_ENDPOINT", Endpoint),
            ("SOUNDING_OTLP_CERTIFICATE", Write("ca.pem", _ca.ExportCertificatePem())));

        Assert.False(await agent.SendAsync(Samples.Tick(DateTimeOffset.UtcNow, Samples.Usage())));
        Assert.Equal(1, agent.Buffer.Count);
    }

    private bool Trusted(X509Certificate2 certificate)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(_ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(certificate);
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
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }

    private static X509Certificate2 Issued(X509Certificate2 ca, string name, bool server)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [server ? new Oid("1.3.6.1.5.5.7.3.1") : new Oid("1.3.6.1.5.5.7.3.2")], false));
        if (server)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
        }

        using var certificate = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(50), RandomNumberGenerator.GetBytes(8));
        return certificate.CopyWithPrivateKey(key);
    }
}
