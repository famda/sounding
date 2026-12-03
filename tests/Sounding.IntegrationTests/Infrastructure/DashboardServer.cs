using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Sounding.Dashboard;
using Sounding.Dashboard.Data;
using Sounding.Dashboard.Otlp;

namespace Sounding.IntegrationTests.Infrastructure;

// The dashboard in-process on Kestrel, as agents reach it: its UI port (a free one) and the OTLP port, 4318. One at a
// time, since the OTLP port is fixed: every test using it is in the OTLP port collection.
public sealed class DashboardServer : IAsyncLifetime
{
    private WebApplicationFactory<DashboardOptions> _factory = null!;

    public TestDatabase Database { get; } = new();
    public NpgsqlDataSource Db => Database.DataSource;
    public static Uri Otlp { get; } = new($"http://127.0.0.1:{OtlpEndpoints.Port}/");
    public Uri Ui { get; private set; } = null!;
    public HttpClient Client { get; } = new();
    public IServiceProvider Services => _factory.Services;

    public async ValueTask InitializeAsync()
    {
        await Database.InitializeAsync();
        _factory = await StartAsync(Database.ConnectionString);
        Ui = new Uri(_factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .Select(a => new Uri(a))
            .Single(a => a.Port != OtlpEndpoints.Port), "/");
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
        await Database.DisposeAsync();
    }

    // A dashboard whose database is ready, unless it can't be reached.
    public static async Task<WebApplicationFactory<DashboardOptions>> StartAsync(string connectionString, bool waitForDatabase = true)
    {
        var factory = new WebApplicationFactory<DashboardOptions>().WithWebHostBuilder(builder => builder
            .UseSetting("CONNECTION_STRING", connectionString)
            .UseSetting(WebHostDefaults.ServerUrlsKey, "http://127.0.0.1:0"));
        factory.UseKestrel();
        factory.StartServer();
        if (waitForDatabase)
        {
            await factory.Services.GetRequiredService<DatabaseState>().Ready.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        return factory;
    }
}

[CollectionDefinition(Name)]
public sealed class OtlpPort : ICollectionFixture<DashboardServer>
{
    public const string Name = "OTLP port";
}
