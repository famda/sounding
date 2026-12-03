using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Sounding.Agent.Reporting;

// Every figure of a sample as a sounding.* gauge, recorded just before the gauges are flushed. Percentages are sent as
// ratios (0–1); counts since a start are sent as they were read. Receivers trim what they don't need. Synchronous gauges
// take their attributes without allocating, where an observable one copies them for each point.
public sealed class AgentMetrics : IDisposable
{
    // How many series a list can hold: the SDK reserves storage for each metric's limit up front, 2,000 by default.
    // Lists a sampler doesn't cap get room for a large host (a Docker host has an interface per container); beyond it,
    // the SDK puts the rest in one overflow series.
    private const int Few = 16;
    private const int Devices = 64;
    private const int Interfaces = 256;
    private const int LogicalCpus = 1024;

    private readonly Meter _meter;
    private readonly Dictionary<string, int> _limits = [];
    private readonly List<Action<TickRecord>> _recorders = [];

    public AgentMetrics(Meter meter) => _meter = meter;

    // Records the sample's figures for the next export. The gauges are created on first use: an agent whose gauges never
    // go out never holds them.
    public void Record(TickRecord tick)
    {
        if (_recorders.Count == 0)
        {
            ContainerGauges();
            NetworkGauges();
            ProcessGauges();
            HostGauges();
        }

        foreach (var record in _recorders) record(tick);
    }

    public void Dispose() => _meter.Dispose();

    // The most series the metric can have at once; a single value needs one.
    public int SeriesLimit(string name) => _limits.GetValueOrDefault(name, 1);

    private void ContainerGauges()
    {
        Gauge("sounding.container.cpu.usage", "{cpu}", static t => t.Usage?.CpuCores);
        Gauge("sounding.container.cpu.host_utilization", "1", static t => t.Usage?.CpuPercentOfHost / 100);
        Gauge("sounding.container.cpu.limit", "{cpu}", static t => t.Usage?.CpuLimitCores);
        Gauge("sounding.container.memory.usage", "By", static t => t.Usage?.MemoryBytes);
        Gauge("sounding.container.memory.limit", "By", static t => t.Usage?.MemoryLimitBytes);
        Gauge("sounding.container.disk.read.rate", "By/s", static t => t.Usage?.IoReadBytesPerSecond);
        Gauge("sounding.container.disk.write.rate", "By/s", static t => t.Usage?.IoWriteBytesPerSecond);
        Gauge("sounding.container.disk.usage", "By", static t => t.Usage?.DiskUsedBytes);
        Gauge("sounding.container.network.receive.rate", "By/s", static t => t.Usage?.NetReceiveBytesPerSecond);
        Gauge("sounding.container.network.transmit.rate", "By/s", static t => t.Usage?.NetTransmitBytesPerSecond);
        Gauge("sounding.container.gpu.utilization", "1", static t => t.Usage?.GpuPercent / 100);
        Gauge("sounding.container.gpu.memory.usage", "By", static t => t.Usage?.GpuMemoryBytes);

        Each(Few, static t => Pressures(t.Usage?.Detail?.Pressure), PressureTags)
            .Gauge("sounding.container.pressure", "1", static p => p.Value / 100);

        Gauge("sounding.container.cpu.throttled", "1", static t => t.Usage?.Detail?.Throttling?.ThrottledPercent / 100);
        Gauge("sounding.container.cpu.throttled.time.rate", "ms/s", static t => t.Usage?.Detail?.Throttling?.ThrottledMillisecondsPerSecond);
        Gauge("sounding.container.cpu.throttled.periods", "{period}", static t => t.Usage?.Detail?.Throttling?.ThrottledPeriodsTotal);
        Gauge("sounding.container.tasks", "{task}", static t => t.Usage?.Detail?.Tasks);
        Gauge("sounding.container.tasks.limit", "{task}", static t => t.Usage?.Detail?.TasksLimit);
        Gauge("sounding.container.tasks.started.rate", "{task}/s", static t => t.Usage?.Detail?.TasksStartedPerSecond);

        Gauge("sounding.container.memory.anon", "By", static t => t.Usage?.Detail?.Memory?.Anon);
        Gauge("sounding.container.memory.file", "By", static t => t.Usage?.Detail?.Memory?.File);
        Gauge("sounding.container.memory.kernel", "By", static t => t.Usage?.Detail?.Memory?.Kernel);
        Gauge("sounding.container.memory.shmem", "By", static t => t.Usage?.Detail?.Memory?.Shmem);
        Gauge("sounding.container.memory.sock", "By", static t => t.Usage?.Detail?.Memory?.Sock);
        Gauge("sounding.container.memory.peak", "By", static t => t.Usage?.Detail?.Memory?.PeakBytes);
        Gauge("sounding.container.memory.current", "By", static t => t.Usage?.Detail?.Memory?.CurrentBytes);
        Gauge("sounding.container.memory.swap", "By", static t => t.Usage?.Detail?.Memory?.SwapBytes);
        Gauge("sounding.container.memory.inactive_file", "By", static t => t.Usage?.Detail?.Memory?.InactiveFileBytes);
        Gauge("sounding.container.memory.dirty", "By", static t => t.Usage?.Detail?.Memory?.DirtyBytes);
        Gauge("sounding.container.memory.writeback", "By", static t => t.Usage?.Detail?.Memory?.WritebackBytes);
        Gauge("sounding.container.memory.major_faults.rate", "{fault}/s", static t => t.Usage?.Detail?.Memory?.MajorFaultsPerSecond);
        Gauge("sounding.container.memory.refaults.rate", "{fault}/s", static t => t.Usage?.Detail?.Memory?.RefaultsPerSecond);
        Gauge("sounding.container.memory.reclaim.scanned.rate", "By/s", static t => t.Usage?.Detail?.Memory?.ReclaimScannedBytesPerSecond);
        Gauge("sounding.container.memory.reclaimed.rate", "By/s", static t => t.Usage?.Detail?.Memory?.ReclaimedBytesPerSecond);
        Each(Few, static t => MemoryEventsOf(t.Usage?.Detail?.MemoryEvents), static e => new TagList { { "sounding.memory.event", e.Name } })
            .Gauge("sounding.container.memory.events", "{event}", static e => e.Value);

        Each(Devices, static t => t.Usage?.Detail?.IoDevices, static d => new TagList { { "system.device", d.Device } })
            .Gauge("sounding.container.disk.device.read.rate", "By/s", static d => d.ReadBytesPerSecond)
            .Gauge("sounding.container.disk.device.write.rate", "By/s", static d => d.WriteBytesPerSecond)
            .Gauge("sounding.container.disk.device.read.ops.rate", "{operation}/s", static d => d.ReadOpsPerSecond)
            .Gauge("sounding.container.disk.device.write.ops.rate", "{operation}/s", static d => d.WriteOpsPerSecond);
        Gauge("sounding.container.disk.free", "By", static t => t.Usage?.Detail?.DiskFreeBytes);
        Gauge("sounding.container.disk.growth.rate", "By/h", static t => t.Usage?.Detail?.DiskGrowthBytesPerHour);
        Gauge("sounding.container.files", "{file}", static t => t.Usage?.Detail?.FileCount);
        Gauge("sounding.container.open_files", "{file}", static t => t.Usage?.Detail?.OpenFiles);
        Gauge("sounding.container.open_files.uncounted", "{process}", static t => t.Usage?.Detail?.OpenFilesUncounted);
        Each(Devices, static t => t.Usage?.Detail?.Mounts, static m => new TagList
            {
                { "system.filesystem.mountpoint", m.MountPoint },
                { "system.device", m.Source },
                { "system.filesystem.type", m.FileSystem },
            })
            .Gauge("sounding.container.filesystem.limit", "By", static m => m.TotalBytes)
            .Gauge("sounding.container.filesystem.usage", "By", static m => m.UsedBytes)
            .Gauge("sounding.container.filesystem.free", "By", static m => m.FreeBytes)
            .Gauge("sounding.container.filesystem.inodes", "{inode}", static m => m.InodesTotal)
            .Gauge("sounding.container.filesystem.inodes.free", "{inode}", static m => m.InodesFree);

        Each(Devices, static t => t.Usage?.Detail?.Gpus, static g => new TagList { { "hw.id", g.PciBusId } })
            .Gauge("sounding.container.gpu.device.utilization", "1", static g => g.Percent / 100)
            .Gauge("sounding.container.gpu.device.memory.usage", "By", static g => g.MemoryBytes)
            .Gauge("sounding.container.gpu.device.host_to_device.rate", "By/s", static g => g.HostToDeviceBytesPerSecond)
            .Gauge("sounding.container.gpu.device.device_to_host.rate", "By/s", static g => g.DeviceToHostBytesPerSecond)
            .Gauge("sounding.container.gpu.device.launches.rate", "{launch}/s", static g => g.LaunchesPerSecond)
            .Gauge("sounding.container.gpu.device.kernel.duration", "us", static g => g.AverageKernelMicroseconds);
        Gauge("sounding.container.gpu.memory.peak", "By", static t => t.Usage?.Detail?.GpuMemoryPeakBytes);
        Gauge("sounding.container.gpu.allocation_failures", "{failure}", static t => t.Usage?.Detail?.GpuAllocationFailures);
        Each(GpuMeterSampler.KernelsListed, static t => t.Usage?.Detail?.GpuKernels, static k => new TagList { { "sounding.gpu.kernel", k.Name } })
            .Gauge("sounding.container.gpu.kernel.utilization", "1", static k => k.BusyPercent / 100)
            .Gauge("sounding.container.gpu.kernel.launches.rate", "{launch}/s", static k => k.LaunchesPerSecond)
            .Gauge("sounding.container.gpu.kernel.duration", "us", static k => k.AverageMicroseconds);

        Gauge("sounding.container.logs.lines.rate", "{line}/s", static t => t.Usage?.Detail?.Logs?.LinesPerSecond);
        Gauge("sounding.container.logs.errors.rate", "{line}/s", static t => t.Usage?.Detail?.Logs?.ErrorsPerSecond);
        Gauge("sounding.container.logs.warnings.rate", "{line}/s", static t => t.Usage?.Detail?.Logs?.WarningsPerSecond);
        Gauge("sounding.container.logs.bytes.rate", "By/s", static t => t.Usage?.Detail?.Logs?.BytesPerSecond);
    }

    private void NetworkGauges()
    {
        InterfaceGauges("sounding.container", static t => t.Usage?.Detail?.Interfaces);
        TcpGauges("sounding.container", static t => t.Usage?.Detail?.Tcp);
        UdpGauges("sounding.container", static t => t.Usage?.Detail?.Udp);
        ConntrackGauges("sounding.container", static t => t.Usage?.Detail?.Conntrack);
        Each(Few, static t => TrafficOf(t.Usage?.Detail?.Traffic), static s => new TagList
            {
                { "sounding.network.scope", s.Scope },
                { "network.io.direction", s.Direction },
            })
            .Gauge("sounding.container.network.traffic.rate", "By/s", static s => s.Value);
        Gauge("sounding.container.dns.lookups.rate", "{lookup}/s", static t => t.Usage?.Detail?.Dns?.LookupsPerSecond);
        Gauge("sounding.container.dns.failures.rate", "{lookup}/s", static t => t.Usage?.Detail?.Dns?.FailuresPerSecond);
        Gauge("sounding.container.dns.reply.duration", "ms", static t => t.Usage?.Detail?.Dns?.AverageReplyMs);

        Gauge("sounding.container.network.connections", "{connection}", static t => t.Network?.ConnectionsTotal);
        Gauge("sounding.container.network.listen_backlog.limit", "{connection}", static t => t.Network?.ListenBacklogLimit);
        Each(Few, static t => t.Network?.SocketStates, static s => new TagList { { "network.connection.state", s.Key } })
            .Gauge("sounding.container.network.sockets", "{socket}", static s => s.Value);
        Each(1, static t => t.Network?.Ephemeral is { } e ? new[] { e } : null, static e => new TagList { { "network.peer.address", e.Destination } })
            .Gauge("sounding.container.network.ephemeral_ports.utilization", "1", static e => e.UsedPercent / 100)
            .Gauge("sounding.container.network.ephemeral_ports.usage", "{port}", static e => e.InUse)
            .Gauge("sounding.container.network.ephemeral_ports.limit", "{port}", static e => e.Range);
        Gauge("sounding.container.network.untracked.transmit.rate", "By/s", static t => t.Network?.Untracked?.OutBytesPerSecond);
        Gauge("sounding.container.network.untracked.receive.rate", "By/s", static t => t.Network?.Untracked?.InBytesPerSecond);
        Gauge("sounding.container.network.untracked.transmit", "By", static t => t.Network?.Untracked?.OutBytes);
        Gauge("sounding.container.network.untracked.receive", "By", static t => t.Network?.Untracked?.InBytes);

        Each(TrafficSampler.MaxListed, static t => t.Network?.Listening, static l =>
            {
                var tags = new TagList
                {
                    { "network.transport", l.Protocol },
                    { "network.local.address", l.Address },
                    { "network.local.port", l.Port },
                };
                if (l.Process is { } process) tags.Add("process.executable.name", process);
                return tags;
            })
            .Gauge("sounding.listener.accept_queue", "{connection}", static l => l.AcceptQueue)
            .Gauge("sounding.listener.clients", "{client}", static l => l.Clients)
            .Gauge("sounding.listener.clients.internet", "{client}", static l => l.InternetClients)
            .Gauge("sounding.listener.clients.host", "{client}", static l => l.HostClients);

        Each(TrafficSampler.MaxListed, static t => t.Network?.Lookups, static d => new TagList
            {
                { "dns.question.name", d.Name },
                { "sounding.dns.result", d.Result },
            })
            .Gauge("sounding.dns.lookup.duration", "ms", static d => d.LatencyMs);

        Each(RequestTracker.MaxListed, static t => t.Network?.Requests, static r =>
            {
                var tags = new TagList
                {
                    { "network.protocol.name", r.Protocol },
                    { "sounding.request.role", r.Role },
                    { "network.peer.address", r.Peer },
                    { "network.peer.port", r.Port },
                    { "sounding.request.operation", r.Operation },
                };
                if (r.PeerName is { } name) tags.Add("sounding.peer.name", name);
                if (r.Process is { } process) tags.Add("process.executable.name", process);
                return tags;
            })
            .Gauge("sounding.request.rate", "{request}/s", static r => r.RequestsPerSecond)
            .Gauge("sounding.request.errors.rate", "{request}/s", static r => r.ErrorsPerSecond)
            .Gauge("sounding.request.duration.p50", "ms", static r => r.P50Ms)
            .Gauge("sounding.request.duration.p95", "ms", static r => r.P95Ms)
            .Gauge("sounding.request.size", "By", static r => r.RequestBytes)
            .Gauge("sounding.response.size", "By", static r => r.ResponseBytes)
            .Gauge("sounding.request.per_connection", "{request}", static r => r.RequestsPerConnection);

        Each(TrafficSampler.MaxPeers, static t => t.Network?.Peers, static p =>
            {
                var tags = new TagList
                {
                    { "network.transport", p.Protocol },
                    { "network.peer.address", p.Address },
                    { "network.peer.port", p.Port },
                    { "sounding.peer.inbound", p.Inbound },
                    { "sounding.peer.internet", p.Internet },
                };
                if (p.Name is { } name) tags.Add("sounding.peer.name", name);
                return tags;
            })
            .Gauge("sounding.peer.traffic.rate", "By/s", static p => p.BytesPerSecond)
            .Gauge("sounding.peer.traffic", "By", static p => p.Bytes);
    }

    private void ProcessGauges()
    {
        Each(ProcessSampler.MaxProcesses, static t => t.Processes, static p =>
            {
                var tags = new TagList { { "process.pid", p.Pid }, { "process.executable.name", p.Name } };
                if (p.User is { } user) tags.Add("process.owner", user);
                return tags;
            })
            .Gauge("sounding.process.cpu.usage", "{cpu}", static p => p.CpuCores)
            .Gauge("sounding.process.cpu.time", "s", static p => p.CpuSeconds)
            .Gauge("sounding.process.cpu.wait.rate", "ms/s", static p => p.WaitMillisecondsPerSecond)
            .Gauge("sounding.process.context_switches.voluntary.rate", "{switch}/s", static p => p.VoluntarySwitchesPerSecond)
            .Gauge("sounding.process.context_switches.involuntary.rate", "{switch}/s", static p => p.InvoluntarySwitchesPerSecond)
            .Gauge("sounding.process.threads", "{thread}", static p => p.Threads)
            .Gauge("sounding.process.memory.usage", "By", static p => p.MemoryBytes)
            .Gauge("sounding.process.memory.pss", "By", static p => p.PssBytes)
            .Gauge("sounding.process.memory.anon", "By", static p => p.AnonBytes)
            .Gauge("sounding.process.memory.file", "By", static p => p.FileBytes)
            .Gauge("sounding.process.memory.shmem", "By", static p => p.ShmemBytes)
            .Gauge("sounding.process.memory.swap", "By", static p => p.SwapBytes)
            .Gauge("sounding.process.oom_score", "1", static p => p.OomScore)
            .Gauge("sounding.process.disk.read.rate", "By/s", static p => p.ReadBytesPerSecond)
            .Gauge("sounding.process.disk.write.rate", "By/s", static p => p.WriteBytesPerSecond)
            .Gauge("sounding.process.disk.read", "By", static p => p.ReadBytesTotal)
            .Gauge("sounding.process.disk.write", "By", static p => p.WriteBytesTotal)
            .Gauge("sounding.process.open_files", "{file}", static p => p.OpenFiles)
            .Gauge("sounding.process.open_files.limit", "{file}", static p => p.OpenFilesLimit)
            .Gauge("sounding.process.connections", "{connection}", static p => p.Connections)
            .Gauge("sounding.process.gpu.utilization", "1", static p => p.GpuPercent / 100)
            .Gauge("sounding.process.gpu.memory.usage", "By", static p => p.GpuMemoryBytes)
            .Gauge("sounding.process.gpu.memory.peak", "By", static p => p.GpuMemoryPeakBytes);

        Each(ProcessSampler.ThreadedProcesses * ProcessSampler.HotThreadsListed, static t => HotThreads(t.Processes), static h => new TagList
            {
                { "process.pid", h.Process.Pid },
                { "process.executable.name", h.Process.Name },
                { "thread.id", h.Thread.Tid },
                { "thread.name", h.Thread.Name },
            })
            .Gauge("sounding.thread.cpu.usage", "{cpu}", static h => h.Thread.CpuCores);
    }

    private void HostGauges()
    {
        Gauge("sounding.host.uptime", "s", static t => t.Host?.System.UptimeSeconds);
        Gauge("sounding.host.load.1m", "{process}", static t => Load(t, 0));
        Gauge("sounding.host.load.5m", "{process}", static t => Load(t, 1));
        Gauge("sounding.host.load.15m", "{process}", static t => Load(t, 2));

        Gauge("sounding.host.cpu.logical_count", "{cpu}", static t => t.Host?.Cpu?.LogicalCores);
        Gauge("sounding.host.cpu.utilization", "1", static t => t.Host?.Cpu?.UsagePercent / 100);
        Each(LogicalCpus, static t => Cores(t.Host?.Cpu), static c => new TagList { { "cpu.logical_number", c.Index } })
            .Gauge("sounding.host.cpu.core.utilization", "1", static c => c.Value / 100);
        Each(Few, static t => ModesOf(t.Host?.Cpu?.Split), static m => new TagList { { "cpu.mode", m.Name } })
            .Gauge("sounding.host.cpu.mode.utilization", "1", static m => m.Value / 100);
        Gauge("sounding.host.processes.running", "{process}", static t => t.Host?.Cpu?.Activity?.Running);
        Gauge("sounding.host.processes.blocked", "{process}", static t => t.Host?.Cpu?.Activity?.Blocked);
        Gauge("sounding.host.processes.started.rate", "{process}/s", static t => t.Host?.Cpu?.Activity?.ProcessesStartedPerSecond);
        Gauge("sounding.host.context_switches.rate", "{switch}/s", static t => t.Host?.Cpu?.Activity?.ContextSwitchesPerSecond);

        Gauge("sounding.host.memory.limit", "By", static t => t.Host?.Memory?.TotalBytes);
        Gauge("sounding.host.memory.usage", "By", static t => t.Host?.Memory?.UsedBytes);
        Gauge("sounding.host.memory.available", "By", static t => t.Host?.Memory?.AvailableBytes);
        Gauge("sounding.host.memory.cached", "By", static t => t.Host?.Memory?.CachedBytes);
        Gauge("sounding.host.memory.utilization", "1", static t => t.Host?.Memory?.UsagePercent / 100);
        Gauge("sounding.host.memory.swap.limit", "By", static t => t.Host?.Memory?.SwapTotalBytes);
        Gauge("sounding.host.memory.swap.usage", "By", static t => t.Host?.Memory?.SwapUsedBytes);
        Gauge("sounding.host.memory.swap.in.rate", "By/s", static t => t.Host?.Memory?.SwapInBytesPerSecond);
        Gauge("sounding.host.memory.swap.out.rate", "By/s", static t => t.Host?.Memory?.SwapOutBytesPerSecond);
        Gauge("sounding.host.memory.major_faults.rate", "{fault}/s", static t => t.Host?.Memory?.MajorFaultsPerSecond);
        Gauge("sounding.host.memory.dirty", "By", static t => t.Host?.Memory?.DirtyBytes);
        Gauge("sounding.host.memory.writeback", "By", static t => t.Host?.Memory?.WritebackBytes);
        Gauge("sounding.host.memory.committed", "By", static t => t.Host?.Memory?.CommittedBytes);
        Gauge("sounding.host.memory.commit_limit", "By", static t => t.Host?.Memory?.CommitLimitBytes);
        Gauge("sounding.host.memory.slab.reclaimable", "By", static t => t.Host?.Memory?.SlabReclaimableBytes);
        Gauge("sounding.host.memory.slab.unreclaimable", "By", static t => t.Host?.Memory?.SlabUnreclaimableBytes);
        Gauge("sounding.host.memory.reclaim.scanned.rate", "By/s", static t => t.Host?.Memory?.ReclaimScannedBytesPerSecond);
        Gauge("sounding.host.memory.reclaimed.rate", "By/s", static t => t.Host?.Memory?.ReclaimedBytesPerSecond);

        Each(Few, static t => Pressures(t.Host?.Pressure), PressureTags)
            .Gauge("sounding.host.pressure", "1", static p => p.Value / 100);
        Each(Devices, static t => t.Host?.Temperatures, static s => new TagList
            {
                { "sounding.sensor.source", s.Source },
                { "sounding.sensor.label", s.Label },
            })
            .Gauge("sounding.host.temperature", "Cel", static s => s.Celsius)
            .Gauge("sounding.host.temperature.high", "Cel", static s => s.HighCelsius)
            .Gauge("sounding.host.temperature.critical", "Cel", static s => s.CriticalCelsius);
        Gauge("sounding.host.open_files", "{file}", static t => t.Host?.Files?.Open);
        Gauge("sounding.host.open_files.limit", "{file}", static t => t.Host?.Files?.Max);

        Gauge("sounding.host.disk.read.rate", "By/s", static t => t.Host?.Disk.ReadBytesPerSecond);
        Gauge("sounding.host.disk.write.rate", "By/s", static t => t.Host?.Disk.WriteBytesPerSecond);
        Each(Devices, static t => t.Host?.Disk.Devices, static d => new TagList { { "system.device", d.Name } })
            .Gauge("sounding.host.disk.device.read.rate", "By/s", static d => d.ReadBytesPerSecond)
            .Gauge("sounding.host.disk.device.write.rate", "By/s", static d => d.WriteBytesPerSecond)
            .Gauge("sounding.host.disk.device.read.ops.rate", "{operation}/s", static d => d.ReadOpsPerSecond)
            .Gauge("sounding.host.disk.device.write.ops.rate", "{operation}/s", static d => d.WriteOpsPerSecond)
            .Gauge("sounding.host.disk.device.utilization", "1", static d => d.BusyPercent / 100)
            .Gauge("sounding.host.disk.device.read.latency", "ms", static d => d.ReadLatencyMs)
            .Gauge("sounding.host.disk.device.write.latency", "ms", static d => d.WriteLatencyMs)
            .Gauge("sounding.host.disk.device.queue_depth", "{request}", static d => d.QueueDepth);
        // The host's volumes come from whichever agent can read them, as the dashboard shows them.
        Each(Devices, static t => t.HostDisks ?? t.Host?.Disk.Volumes, static v =>
            {
                var tags = new TagList { { "system.filesystem.mountpoint", v.Path }, { "system.device", v.Name } };
                if (v.Format is { } format) tags.Add("system.filesystem.type", format);
                return tags;
            })
            .Gauge("sounding.host.filesystem.limit", "By", static v => v.Error is null ? v.TotalBytes : null)
            .Gauge("sounding.host.filesystem.usage", "By", static v => v.Error is null ? v.UsedBytes : null)
            .Gauge("sounding.host.filesystem.free", "By", static v => v.Error is null ? v.FreeBytes : null)
            .Gauge("sounding.host.filesystem.utilization", "1", static v => v.Error is null ? v.UsagePercent / 100 : null)
            .Gauge("sounding.host.filesystem.inodes", "{inode}", static v => v.InodesTotal)
            .Gauge("sounding.host.filesystem.inodes.free", "{inode}", static v => v.InodesFree);

        Gauge("sounding.host.network.receive.rate", "By/s", static t => t.HostNetwork is { Available: true } n ? n.ReceiveBytesPerSecond : null);
        Gauge("sounding.host.network.transmit.rate", "By/s", static t => t.HostNetwork is { Available: true } n ? n.TransmitBytesPerSecond : null);
        InterfaceGauges("sounding.host", static t => t.HostNetwork?.Interfaces);
        TcpGauges("sounding.host", static t => t.HostNetwork?.Tcp);
        UdpGauges("sounding.host", static t => t.HostNetwork?.Udp);
        ConntrackGauges("sounding.host", static t => t.HostNetwork?.Conntrack);

        Each(Devices, static t => t.HostGpu?.Devices, static g => new TagList
            {
                { "hw.id", g.PciBusId ?? g.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { "hw.name", g.Name },
            })
            .Gauge("sounding.host.gpu.utilization", "1", static g => g.UtilizationPercent / 100)
            .Gauge("sounding.host.gpu.memory_controller.utilization", "1", static g => g.MemoryUtilizationPercent / 100)
            .Gauge("sounding.host.gpu.memory.limit", "By", static g => g.MemoryTotalBytes)
            .Gauge("sounding.host.gpu.memory.usage", "By", static g => g.MemoryUsedBytes)
            .Gauge("sounding.host.gpu.memory.utilization", "1", static g => g.MemoryUsagePercent / 100)
            .Gauge("sounding.host.gpu.temperature", "Cel", static g => g.TemperatureCelsius)
            .Gauge("sounding.host.gpu.temperature.headroom", "Cel", static g => g.TemperatureHeadroomCelsius)
            .Gauge("sounding.host.gpu.power.draw", "W", static g => g.PowerDrawWatts)
            .Gauge("sounding.host.gpu.power.limit", "W", static g => g.PowerLimitWatts)
            .Gauge("sounding.host.gpu.fan.speed", "1", static g => g.FanPercent / 100)
            .Gauge("sounding.host.gpu.clock.sm", "MHz", static g => g.ClockSmMhz)
            .Gauge("sounding.host.gpu.clock.sm.max", "MHz", static g => g.ClockSmMaxMhz)
            .Gauge("sounding.host.gpu.clock.memory", "MHz", static g => g.ClockMemoryMhz)
            .Gauge("sounding.host.gpu.clock.memory.max", "MHz", static g => g.ClockMemoryMaxMhz)
            .Gauge("sounding.host.gpu.pcie.generation", "1", static g => g.PcieGeneration)
            .Gauge("sounding.host.gpu.pcie.width", "{lane}", static g => g.PcieWidth)
            .Gauge("sounding.host.gpu.encoder.utilization", "1", static g => g.EncoderPercent / 100)
            .Gauge("sounding.host.gpu.decoder.utilization", "1", static g => g.DecoderPercent / 100)
            .Gauge("sounding.host.gpu.ecc.corrected", "{error}", static g => g.EccCorrected)
            .Gauge("sounding.host.gpu.ecc.uncorrected", "{error}", static g => g.EccUncorrected);
    }

    private void InterfaceGauges(string prefix, Func<TickRecord, IEnumerable<NetworkInterfaceStats>?> interfaces) =>
        Each(Interfaces, interfaces, static i => new TagList { { "network.interface.name", i.Name } })
            .Gauge(prefix + ".network.interface.receive.rate", "By/s", static i => i.ReceiveBytesPerSecond)
            .Gauge(prefix + ".network.interface.transmit.rate", "By/s", static i => i.TransmitBytesPerSecond)
            .Gauge(prefix + ".network.interface.receive.packets.rate", "{packet}/s", static i => i.ReceivePacketsPerSecond)
            .Gauge(prefix + ".network.interface.transmit.packets.rate", "{packet}/s", static i => i.TransmitPacketsPerSecond)
            .Gauge(prefix + ".network.interface.receive", "By", static i => i.ReceiveBytesTotal)
            .Gauge(prefix + ".network.interface.transmit", "By", static i => i.TransmitBytesTotal)
            .Gauge(prefix + ".network.interface.errors", "{error}", static i => i.ErrorsTotal)
            .Gauge(prefix + ".network.interface.drops", "{packet}", static i => i.DropsTotal);

    private void TcpGauges(string prefix, Func<TickRecord, TcpStats?> tcp)
    {
        Gauge(prefix + ".network.tcp.retransmits.rate", "{segment}/s", t => tcp(t)?.RetransmitsPerSecond);
        Gauge(prefix + ".network.tcp.resets_sent.rate", "{segment}/s", t => tcp(t)?.ResetsSentPerSecond);
        Gauge(prefix + ".network.tcp.failed_connects.rate", "{connection}/s", t => tcp(t)?.FailedConnectsPerSecond);
        Gauge(prefix + ".network.tcp.listen_drops.rate", "{connection}/s", t => tcp(t)?.ListenDropsPerSecond);
        Gauge(prefix + ".network.tcp.active_opens.rate", "{connection}/s", t => tcp(t)?.ActiveOpensPerSecond);
        Gauge(prefix + ".network.tcp.passive_opens.rate", "{connection}/s", t => tcp(t)?.PassiveOpensPerSecond);
        Gauge(prefix + ".network.tcp.established", "{connection}", t => tcp(t)?.Established);
    }

    private void UdpGauges(string prefix, Func<TickRecord, UdpStats?> udp)
    {
        Gauge(prefix + ".network.udp.receive_errors.rate", "{datagram}/s", t => udp(t)?.ReceiveErrorsPerSecond);
        Gauge(prefix + ".network.udp.buffer_errors.rate", "{datagram}/s", t => udp(t)?.BufferErrorsPerSecond);
        Gauge(prefix + ".network.udp.no_port.rate", "{datagram}/s", t => udp(t)?.NoPortPerSecond);
    }

    private void ConntrackGauges(string prefix, Func<TickRecord, Conntrack?> conntrack)
    {
        Gauge(prefix + ".network.conntrack.entries", "{entry}", t => conntrack(t)?.Entries);
        Gauge(prefix + ".network.conntrack.limit", "{entry}", t => conntrack(t)?.Max);
    }

    private static double? Load(TickRecord t, int index) =>
        t.Host?.System.LoadAverage is { } load && load.Length > index ? load[index] : null;

    private static (string Resource, string Stall, double? Value)[]? Pressures(Pressure? p) => p is null ? null :
    [
        ("cpu", "some", p.CpuSome), ("cpu", "full", p.CpuFull), ("memory", "some", p.MemorySome),
        ("memory", "full", p.MemoryFull), ("io", "some", p.IoSome), ("io", "full", p.IoFull),
    ];

    private static TagList PressureTags((string Resource, string Stall, double? Value) p) =>
        new() { { "sounding.pressure.resource", p.Resource }, { "sounding.pressure.stall", p.Stall } };

    private static (string Name, long Value)[]? MemoryEventsOf(MemoryEvents? e) => e is null ? null :
        [("high", e.High), ("max", e.Max), ("oom", e.Oom), ("oom_kill", e.OomKill)];

    private static (string Scope, string Direction, double? Value)[]? TrafficOf(TrafficSplit? s) => s is null ? null :
    [
        ("internet", "transmit", s.InternetOutBytesPerSecond), ("internet", "receive", s.InternetInBytesPerSecond),
        ("internal", "transmit", s.InternalOutBytesPerSecond), ("internal", "receive", s.InternalInBytesPerSecond),
        ("network", "transmit", s.NetworkOutBytesPerSecond), ("network", "receive", s.NetworkInBytesPerSecond),
    ];

    private static (string Name, double Value)[]? ModesOf(CpuTimeSplit? s) => s is null ? null :
    [
        ("user", s.User), ("nice", s.Nice), ("system", s.System), ("iowait", s.IoWait),
        ("interrupt", s.Irq), ("softirq", s.SoftIrq), ("steal", s.Steal),
    ];

    private static IEnumerable<(int Index, double Value)>? Cores(CpuStats? cpu) => cpu?.CoreUsagePercent.Select(static (v, i) => (i, v));

    private static IEnumerable<(ProcessUsage Process, ThreadUsage Thread)>? HotThreads(IReadOnlyList<ProcessUsage>? processes) =>
        processes?.SelectMany(static p => p.HotThreads ?? [], static (p, h) => (p, h));

    private void Gauge(string name, string unit, Func<TickRecord, double?> read)
    {
        _limits[name] = 1;
        var gauge = _meter.CreateGauge<double>(name, unit);
        _recorders.Add(t =>
        {
            if (read(t) is { } value) gauge.Record(value);
        });
    }

    private Series<T> Each<T>(int limit, Func<TickRecord, IEnumerable<T>?> items, Func<T, TagList> tags) => new(this, limit, items, tags);

    // One gauge per figure of each item a sample lists (a disk, a process, a peer), told apart by the item's attributes,
    // built once per item for all its gauges.
    private sealed class Series<T>
    {
        private readonly AgentMetrics _metrics;
        private readonly int _limit;
        private readonly Func<TickRecord, IEnumerable<T>?> _items;
        private readonly Func<T, TagList> _tags;
        private readonly List<(Gauge<double> Gauge, Func<T, double?> Read)> _gauges = [];

        public Series(AgentMetrics metrics, int limit, Func<TickRecord, IEnumerable<T>?> items, Func<T, TagList> tags)
        {
            _metrics = metrics;
            _limit = limit;
            _items = items;
            _tags = tags;
            metrics._recorders.Add(RecordAll);
        }

        public Series<T> Gauge(string name, string unit, Func<T, double?> read)
        {
            _metrics._limits[name] = _limit;
            _gauges.Add((_metrics._meter.CreateGauge<double>(name, unit), read));
            return this;
        }

        private void RecordAll(TickRecord tick)
        {
            switch (_items(tick))
            {
                case IReadOnlyList<T> list:
                    for (var i = 0; i < list.Count; i++) RecordItem(list[i]);
                    break;
                case { } items:
                    foreach (var item in items) RecordItem(item);
                    break;
            }
        }

        private void RecordItem(T item)
        {
            var tags = _tags(item);
            foreach (var (gauge, read) in _gauges)
            {
                if (read(item) is { } value) gauge.Record(value, in tags);
            }
        }
    }
}
