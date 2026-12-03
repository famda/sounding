using Sounding.Dashboard.Data;
using Sounding.IntegrationTests.Infrastructure;

namespace Sounding.IntegrationTests.Schema;

public sealed class MigrationTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private NpgsqlDataSource Db => database.DataSource;

    [Fact]
    public async Task Version_2_keeps_one_of_each_event_stored_twice()
    {
        // The database as version 1 left it.
        await Sql.ExecuteAsync(Db, """
            drop index events_once;
            create index events_host_ts on events (host_id, ts);
            alter table containers drop column can_capture;
            insert into hosts (host_id, display_name) values ('host-1', 'edge-1');
            insert into events (host_id, container_id, ts, kind, level, message) values
                ('host-1', 'container-1', '2026-12-02T10:00:00Z', 'process', 'info', 'nginx started'),
                ('host-1', 'container-1', '2026-12-02T10:00:00Z', 'process', 'info', 'nginx started'),
                ('host-1', 'container-1', '2026-12-02T10:00:00Z', 'process', 'info', 'nginx started'),
                ('host-1', 'container-1', '2026-12-02T10:00:00Z', 'process', 'info', 'php-fpm started'),
                ('host-1', 'container-2', '2026-12-02T10:00:00Z', 'process', 'info', 'nginx started'),
                ('host-1', null, '2026-12-02T10:00:00Z', 'host', 'warning', 'Disk almost full'),
                ('host-1', null, '2026-12-02T10:00:00Z', 'host', 'warning', 'Disk almost full');
            """);

        await Sql.ExecuteAsync(Db, DatabaseSchema.Migrations[1].Sql);

        Assert.Equal(4L, await Sql.ScalarAsync<long>(Db, "select count(*) from events"));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(Db, "select count(*) from information_schema.columns where table_name = 'containers' and column_name = 'can_capture'"));
        await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(Db, """
            insert into events (host_id, container_id, ts, kind, level, message)
            values ('host-1', null, '2026-12-02T10:00:00Z', 'host', 'warning', 'Disk almost full')
            """));
    }
}
