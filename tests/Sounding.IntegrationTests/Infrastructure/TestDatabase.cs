using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sounding.Dashboard;
using Sounding.Dashboard.Data;

namespace Sounding.IntegrationTests.Infrastructure;

// A database of its own for each test class, copied from a template the dashboard migrated once per run: a copy
// takes milliseconds, a migration far longer.
public sealed class TestDatabase : IAsyncLifetime
{
    private const string TemplateName = "sounding_template";

    private static readonly NpgsqlConnectionStringBuilder Server = new(
        Environment.GetEnvironmentVariable("SOUNDING_TEST_CONNECTION_STRING")
        ?? throw new InvalidOperationException("SOUNDING_TEST_CONNECTION_STRING is not set: run the tests with .\\platform.ps1 test."));

    private static readonly Lazy<Task> Template = new(CreateTemplateAsync);

    private readonly string _name = $"test_{Guid.NewGuid():N}";

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public string ConnectionString => new NpgsqlConnectionStringBuilder(Server.ConnectionString) { Database = _name }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await Template.Value;
        await ExecuteOnServerAsync($"create database {_name} template {TemplateName}");
        DataSource = NpgsqlDataSource.Create(ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await ExecuteOnServerAsync($"drop database if exists {_name} with (force)");
    }

    public static readonly IOptions<DashboardOptions> Options = Microsoft.Extensions.Options.Options.Create(new DashboardOptions());

    public static FleetRepository Fleet(NpgsqlDataSource dataSource) => new(dataSource, Options);

    // What the dashboard does before it serves anything: migrate, then create the current partitions.
    private static async Task CreateTemplateAsync()
    {
        await ExecuteOnServerAsync($"drop database if exists {TemplateName} with (force)");
        await ExecuteOnServerAsync($"create database {TemplateName}");
        await using var dataSource = NpgsqlDataSource.Create(
            new NpgsqlConnectionStringBuilder(Server.ConnectionString) { Database = TemplateName, Pooling = false }.ConnectionString);
        await DatabaseSchema.MigrateAsync(dataSource, CancellationToken.None);
        await new DatabaseMaintenance(dataSource, Options, NullLogger<DatabaseMaintenance>.Instance)
            .RunAsync(CancellationToken.None);
    }

    private static async Task ExecuteOnServerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Server.ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
