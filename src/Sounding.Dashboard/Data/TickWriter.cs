using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Sounding.Dashboard.Data;

// Stores the ticks agents send, in one transaction per call: the hosts and containers they come from (registering a
// container, or its restart, from the first tick of a new agent process), samples, process history, host data,
// events and stops, then tells the dashboards which hosts changed. Every write is idempotent, so a tick sent twice
// is stored once. Times are the agents' clocks; host data compares only times taken on the same host.
public sealed class TickWriter(NpgsqlDataSource dataSource, IOptions<DashboardOptions> options)
{
    private const double PossibleOutOfMemoryShare = 0.9;
    private static readonly TimeSpan PossibleOutOfMemoryAge = TimeSpan.FromMinutes(5);

    private static readonly string ContainerSampleSql = $"""
        with sample as materialized (select @detail::jsonb as detail)
        insert into container_samples (container_id, ts, cpu_percent_of_host, cpu_cores, cpu_limit_cores,
                                       memory_bytes, memory_limit_bytes, io_read_bps, io_write_bps,
                                       net_rx_bps, net_tx_bps, gpu_percent, gpu_memory_bytes, disk_used_bytes,
                                       {string.Join(", ", SampleColumns.ContainerDetail.Select(c => c.Column))})
        select @container, @ts, @cpuPercent, @cpuCores, @cpuLimit::float8, @memory, @memoryLimit::bigint, @ioRead, @ioWrite,
               @netRx, @netTx, @gpuPercent::float8, @gpuMemory::bigint, @diskUsed::bigint,
               {string.Join(", ", SampleColumns.ContainerDetail.Select(c => c.Sql))}
        from sample
        on conflict do nothing
        """;

    // One agent's copy of the host is kept: the one the host's latest came from, until it stops or has sent nothing
    // newer for the stale period, when the next agent to send one takes over. Its parts (network, GPU, host disk) come
    // from whichever agents keep them; the containers' totals are added.
    private static readonly string HostSampleSql = $$"""
        with snapshot as materialized (
            select @snapshot::jsonb as j
        ),
        owner as (
            select 1 from hosts
            where host_id = @host
              and (leader_container_id is null or leader_container_id = @container or latest_ts is null or latest_ts < @ts - @stale)
        ),
        parts as (
            select part, data from host_parts where host_id = @host and ts > @ts - @stale
        ),
        latest as (
            select distinct on (s.container_id) s.cpu_percent_of_host, s.cpu_cores, s.memory_bytes
            from container_samples s
            join containers c on c.container_id = s.container_id
            where c.host_id = @host
              and c.stopped_at is null
              and c.last_seen > now() - @stale
              and s.ts > @ts - @stale
              and s.ts <= @ts
            order by s.container_id, s.ts desc
        ),
        merged as materialized (
            select jsonb_set(jsonb_set(jsonb_set(jsonb_set((select j from snapshot),
                '{containers}', jsonb_build_object(
                    'count', count(*),
                    'cpuPercentOfHost', round(coalesce(sum(cpu_percent_of_host), 0)::numeric, 2),
                    'cpuCores', round(coalesce(sum(cpu_cores), 0)::numeric, 3),
                    'memoryBytes', coalesce(sum(memory_bytes), 0))),
                '{network}', coalesce((select data from parts where part = 'network'), (select j -> 'network' from snapshot))),
                '{gpu}', coalesce((select data from parts where part = 'gpu'), (select j -> 'gpu' from snapshot))),
                '{disk,volumes}', coalesce((select data from parts where part = 'disk'), (select j #> '{disk,volumes}' from snapshot))) as s
            from latest
            having exists (select 1 from owner)
        ),
        sample as (
            insert into host_samples (host_id, ts,
                                      {{string.Join(", ", SampleColumns.Host.Select(c => c.Column))}},
                                      cores, gpus, temperatures)
            select @host, @ts,
                   {{string.Join(", ", SampleColumns.Host.Select(c => c.Sql))}},
                   {{SampleColumns.HostCoresSql}},
                   {{SampleColumns.HostGpusSql}},
                   {{SampleColumns.HostTemperaturesSql}}
            from merged
            on conflict do nothing
        )
        update hosts
        set last_seen = now(), leader_container_id = @container, latest = merged.s, latest_ts = @ts, latest_container_id = @container
        from merged
        where host_id = @host and (latest_ts is null or latest_ts < @ts)
        """;

    private readonly TimeSpan _stale = TimeSpan.FromSeconds(options.Value.StaleAfterSeconds);

    public async Task WriteAsync(IReadOnlyList<TickRecord> ticks, CancellationToken cancellationToken)
    {
        if (ticks.Count == 0) return;

        // Each container's ticks oldest first: its newest says what the container is now. Containers in id order, so
        // that concurrent writes lock their rows in the same order.
        var containers = ticks
            .GroupBy(static t => t.Agent.ContainerId, StringComparer.Ordinal)
            .OrderBy(static g => g.Key, StringComparer.Ordinal)
            .Select(static g => g.OrderBy(static t => t.At).ToArray())
            .ToArray();

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var registered = await RegisterAsync(connection, transaction, containers, cancellationToken);

        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var container in containers)
        {
            var first = container[0];
            if (registered.TryGetValue(first.Agent.ContainerId, out var registration))
            {
                if (registration.UnreportedStop is { } stop) batch.BatchCommands.Add(Event(first.Agent, stop, first.At));
                batch.BatchCommands.Add(Event(first.Agent, new AgentEvent("lifecycle", "info", "Started"), first.At));
                if (first.Agent.Warning is { } warning) batch.BatchCommands.Add(Event(first.Agent, new AgentEvent("identity", "warning", warning), first.At));
                batch.BatchCommands.Add(Command("""
                    update captures set status = 'failed', finished_at = now()
                    where container_id = @container and status = 'running'
                    """, ("container", first.Agent.ContainerId)));
            }

            foreach (var tick in container)
            {
                AddSamples(batch, tick);
            }

            AddParts(batch, container[^1]);
        }

        foreach (var container in containers)
        {
            foreach (var tick in container)
            {
                if (tick.Host is { } host)
                {
                    batch.BatchCommands.Add(Command(HostSampleSql,
                        ("host", tick.Agent.HostId), ("container", tick.Agent.ContainerId), ("ts", tick.At), ("stale", _stale),
                        ("snapshot", JsonSerializer.Serialize(host, SoundingJson.Stored.HostSnapshot))));
                }
            }
        }

        // After the containers' rows, in the order the schema statements lock the tables.
        foreach (var container in containers)
        {
            foreach (var tick in container)
            {
                foreach (var e in tick.Events ?? [])
                {
                    batch.BatchCommands.Add(Event(tick.Agent, e, tick.At));
                }

                if (tick.Stopped) AddStop(batch, tick);
            }
        }

        foreach (var host in containers.Select(static c => c[0].Agent.HostId).Distinct(StringComparer.Ordinal))
        {
            batch.BatchCommands.Add(Command("select pg_notify(@channel, @host)", ("channel", DatabaseSchema.NotifyChannel), ("host", host)));
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private readonly record struct Registration(AgentEvent? UnreportedStop);

    // Brings the hosts' and containers' rows up to date, and returns the containers whose agent process is new to the
    // database: registered for the first time, or restarted, with what is known of how the previous run ended.
    private async Task<Dictionary<string, Registration>> RegisterAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, TickRecord[][] containers, CancellationToken cancellationToken)
    {
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var agent in containers.Select(static c => c[^1].Agent).DistinctBy(static a => a.HostId, StringComparer.Ordinal).OrderBy(static a => a.HostId, StringComparer.Ordinal))
        {
            batch.BatchCommands.Add(Command("""
                insert into hosts (host_id, display_name, kernel)
                values (@host, @name, @kernel)
                on conflict (host_id) do update
                    set display_name = case when @named then excluded.display_name else hosts.display_name end,
                        kernel = coalesce(excluded.kernel, hosts.kernel)
                    where (@named and hosts.display_name <> excluded.display_name)
                       or (excluded.kernel is not null and hosts.kernel is distinct from excluded.kernel)
                """,
                ("host", agent.HostId), ("name", agent.HostName), ("named", agent.HostNameSet), ("kernel", agent.Kernel)));
        }

        // Before the rows change: the containers whose previous run ended without its stop being recorded. A dashboard
        // storing the same restart at the same time waits on the row below, then finds the process already new.
        var restarted = new NpgsqlBatchCommand("""
            select c.container_id, s.memory_bytes, s.memory_limit_bytes, extract(epoch from x.at - s.ts)::float8
            from unnest(@ids, @processes, @ats) as x(id, process, at)
            join containers c on c.container_id = x.id
            left join lateral (
                select ts, memory_bytes, memory_limit_bytes from container_samples
                where container_id = c.container_id order by ts desc limit 1
            ) s on true
            where c.stopped_at is null and c.process_started_at is not null and c.process_started_at <> x.process
            """);
        restarted.Parameters.AddWithValue("ids", containers.Select(static c => c[0].Agent.ContainerId).ToArray());
        restarted.Parameters.AddWithValue("processes", containers.Select(static c => c[^1].Agent.StartedAt).ToArray());
        restarted.Parameters.AddWithValue("ats", containers.Select(static c => c[0].At).ToArray());
        batch.BatchCommands.Add(restarted);

        foreach (var container in containers)
        {
            var newest = container[^1];
            var detail = newest.Usage?.Detail;
            batch.BatchCommands.Add(Command("""
                insert into containers (container_id, host_id, name, started_at, last_seen, process_started_at,
                                        processes, network, detail, latest, can_capture)
                values (@container, @host, @name, now(), now(), @process,
                        @processes::jsonb, @network::jsonb, @detail::jsonb, @latest::jsonb, @capture)
                on conflict (container_id) do update
                    set host_id = excluded.host_id,
                        name = excluded.name,
                        started_at = case when containers.process_started_at is distinct from excluded.process_started_at
                            then excluded.started_at else containers.started_at end,
                        last_seen = excluded.last_seen,
                        stopped_at = null,
                        restarts = containers.restarts
                            + case when containers.process_started_at is not null and containers.process_started_at <> excluded.process_started_at then 1 else 0 end,
                        process_started_at = excluded.process_started_at,
                        -- A tick the agent kept while it couldn't send carries only what is kept over time.
                        processes = case when @current then excluded.processes else containers.processes end,
                        network = case when @current then excluded.network else containers.network end,
                        detail = case when @sampled then excluded.detail else containers.detail end,
                        -- Rarely changes, and is large: kept as it is unless it did.
                        latest = case when @current and containers.latest is distinct from excluded.latest then excluded.latest else containers.latest end,
                        can_capture = excluded.can_capture
                returning started_at = now()
                """,
                ("container", newest.Agent.ContainerId), ("host", newest.Agent.HostId), ("name", newest.Agent.Name),
                ("process", newest.Agent.StartedAt),
                ("processes", JsonSerializer.Serialize(newest.Processes ?? [], SoundingJson.Stored.IReadOnlyListProcessUsage)),
                ("network", newest.Network is null ? null : JsonSerializer.Serialize(newest.Network, SoundingJson.Stored.NetworkActivity)),
                ("sampled", newest.Usage is not null),
                ("current", newest.Network is not null),
                ("detail", detail is null ? null : JsonSerializer.Serialize(ContainerDetailSplit.PerSample(detail), SoundingJson.Stored.ContainerDetail)),
                ("latest", detail is null ? null : JsonSerializer.Serialize(ContainerDetailSplit.Latest(detail), SoundingJson.Stored.ContainerDetail)),
                ("capture", newest.Agent.CanCapture)));
        }

        var unreported = new Dictionary<string, AgentEvent>(StringComparer.Ordinal);
        var registered = new Dictionary<string, Registration>(StringComparer.Ordinal);
        // The hosts' upserts return nothing: the first result is the restarted containers.
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            unreported[reader.GetString(0)] = UnreportedStop(
                reader.IsDBNull(1) ? null : reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetDouble(3));
        }

        foreach (var container in containers)
        {
            await reader.NextResultAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            if (reader.GetBoolean(0))
            {
                var id = container[0].Agent.ContainerId;
                registered[id] = new Registration(unreported.GetValueOrDefault(id));
            }
        }

        return registered;
    }

    // The previous run of this container ended without its stop being recorded: the kernel or the runtime killed it
    // at once, agent included (Kubernetes kills a container's every process on OOM: memory.oom.group), or its host
    // went away. Which of these is not recorded anywhere, so the last memory sample is reported as evidence, never as
    // the cause: a forced kill can follow a high sample, and a sudden spike a low one.
    private static AgentEvent UnreportedStop(long? memory, long? limit, double? age)
    {
        const string stopped = "Restarted after stopping without warning";
        if (memory is not { } used || limit is not > 0 || age is not { } seconds)
        {
            return new AgentEvent("lifecycle", "warning", $"{stopped}: killed at once (forced, or out of memory), or its host stopped");
        }

        var evidence = string.Create(CultureInfo.InvariantCulture,
            $"its last sample, {Age(seconds)} before this start, had memory at {used * 100.0 / limit:0}% of its limit");
        return new AgentEvent("lifecycle", "warning", used >= limit * PossibleOutOfMemoryShare && seconds <= PossibleOutOfMemoryAge.TotalSeconds
            ? $"{stopped}, possibly out of memory: {evidence}"
            : $"{stopped}: killed at once (forced, or out of memory), or its host stopped; {evidence}");
    }

    private static string Age(double seconds) => seconds < 120
        ? string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, seconds):0} s")
        : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60:0} min");

    private static void AddSamples(NpgsqlBatch batch, TickRecord tick)
    {
        var container = tick.Agent.ContainerId;
        if (tick.KeepProcesses && tick.Processes is { Count: > 0 } processes)
        {
            batch.BatchCommands.Add(Command("""
                insert into process_samples (container_id, ts, pid, started_at, name, command, user_name, state, threads, cpu_cores, cpu_seconds,
                                             memory_bytes, gpu_percent, gpu_memory_bytes, read_bps, write_bps, read_bytes, write_bytes, parent_pid)
                select @container, @ts, x.pid, x."startedAt", x.name, x."commandLine", x."user", x.state, x.threads, x."cpuCores", x."cpuSeconds",
                       x."memoryBytes", x."gpuPercent", x."gpuMemoryBytes", x."readBytesPerSecond", x."writeBytesPerSecond", x."readBytesTotal", x."writeBytesTotal",
                       x."parentPid"
                from jsonb_to_recordset(@processes::jsonb) as x(
                    pid int, "startedAt" timestamptz, name text, "commandLine" text, "user" text, state text, threads int, "cpuCores" float8,
                    "cpuSeconds" float8, "memoryBytes" bigint, "gpuPercent" float8, "gpuMemoryBytes" bigint, "readBytesPerSecond" float8,
                    "writeBytesPerSecond" float8, "readBytesTotal" bigint, "writeBytesTotal" bigint, "parentPid" int)
                on conflict do nothing
                """,
                ("container", container), ("ts", tick.At),
                ("processes", JsonSerializer.Serialize(processes, SoundingJson.Stored.IReadOnlyListProcessUsage))));
        }

        if (tick.Usage is { } usage)
        {
            batch.BatchCommands.Add(Command(ContainerSampleSql,
                ("container", container), ("ts", tick.At), ("cpuPercent", usage.CpuPercentOfHost), ("cpuCores", usage.CpuCores),
                ("cpuLimit", usage.CpuLimitCores), ("memory", usage.MemoryBytes), ("memoryLimit", usage.MemoryLimitBytes),
                ("ioRead", usage.IoReadBytesPerSecond), ("ioWrite", usage.IoWriteBytesPerSecond),
                ("netRx", usage.NetReceiveBytesPerSecond), ("netTx", usage.NetTransmitBytesPerSecond),
                ("gpuPercent", usage.GpuPercent), ("gpuMemory", usage.GpuMemoryBytes), ("diskUsed", usage.DiskUsedBytes),
                ("detail", usage.Detail is { } detail
                    ? JsonSerializer.Serialize(ContainerDetailSplit.PerSample(detail), SoundingJson.Stored.ContainerDetail)
                    : null)));
        }
    }

    // A part is kept from one agent: replaced by the same agent's newer copy, or by another's once it went stale.
    private void AddParts(NpgsqlBatch batch, TickRecord tick)
    {
        if (tick.HostNetwork is { } network) Part("network", JsonSerializer.Serialize(network, SoundingJson.Stored.NetworkStats));
        if (tick.HostGpu is { } gpu) Part("gpu", JsonSerializer.Serialize(gpu, SoundingJson.Stored.GpuStats));
        if (tick.HostDisks is { } disks) Part("disk", JsonSerializer.Serialize(disks, SoundingJson.Stored.IReadOnlyListDiskVolume));

        void Part(string part, string data) => batch.BatchCommands.Add(Command("""
            insert into host_parts (host_id, part, ts, container_id, data)
            values (@host, @part, @ts, @container, @data::jsonb)
            on conflict (host_id, part) do update
                set ts = excluded.ts, container_id = excluded.container_id, data = excluded.data
                where (host_parts.container_id = excluded.container_id and host_parts.ts < excluded.ts)
                   or host_parts.ts < excluded.ts - @stale
            """,
            ("host", tick.Agent.HostId), ("part", part), ("ts", tick.At), ("container", tick.Agent.ContainerId), ("data", data), ("stale", _stale)));
    }

    private static void AddStop(NpgsqlBatch batch, TickRecord tick)
    {
        var exit = tick.Exit;
        batch.BatchCommands.Add(Command("""
            update containers set stopped_at = now(), exit_code = @code, exit_signal = @signal, stop_seconds = @stop
            where container_id = @container
            """,
            ("container", tick.Agent.ContainerId), ("code", exit?.Code), ("signal", exit?.Signal), ("stop", exit?.StopSeconds)));
        batch.BatchCommands.Add(Event(tick.Agent, new AgentEvent("lifecycle", exit is { Code: not 0 and not null } or { Signal: not null } ? "warning" : "info",
            exit is null ? "Stopped" : exit.Signal is { } signal ? $"Stopped by signal {signal}" : $"Exited with code {exit.Code}"), tick.At));
        batch.BatchCommands.Add(Command(
            "update hosts set leader_container_id = null where host_id = @host and leader_container_id = @container",
            ("host", tick.Agent.HostId), ("container", tick.Agent.ContainerId)));
    }

    private static NpgsqlBatchCommand Event(TickAgent agent, AgentEvent e, DateTimeOffset at) => Command(
        "insert into events (host_id, container_id, ts, kind, level, message) values (@host, @container, @ts, @kind, @level, @message) on conflict do nothing",
        ("host", agent.HostId), ("container", agent.ContainerId), ("ts", at), ("kind", e.Kind), ("level", e.Level), ("message", e.Message));

    private static NpgsqlBatchCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }
}
