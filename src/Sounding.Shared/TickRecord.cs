namespace Sounding.Shared;

// One tick of one agent, as it sends it to the dashboard: everything the dashboard stores of that moment, timed by the
// agent's clock. Fields are only ever added, never renamed or repurposed: a dashboard ignores the fields it doesn't
// know and reads a missing one as absent, so agents and dashboards of different versions work together.
public sealed record TickRecord(
    DateTimeOffset At,
    TickAgent Agent,
    ContainerUsage? Usage = null,
    IReadOnlyList<ProcessUsage>? Processes = null,
    // Whether this tick's processes are also kept as history: every few ticks, not every one.
    bool KeepProcesses = false,
    NetworkActivity? Network = null,
    HostSnapshot? Host = null,
    // The parts of the host only some agents can sample: the dashboard keeps one agent's copy of each.
    NetworkStats? HostNetwork = null,
    GpuStats? HostGpu = null,
    IReadOnlyList<DiskVolume>? HostDisks = null,
    IReadOnlyList<AgentEvent>? Events = null,
    // The agent's last tick: its container is stopping, with the exit status when it is known.
    bool Stopped = false,
    ExitStatus? Exit = null);

// Who sent the tick. StartedAt is when the agent's process started: a new value is a restart of the container.
public sealed record TickAgent(
    string HostId,
    string HostName,
    bool HostNameSet,
    string ContainerId,
    string Name,
    DateTimeOffset StartedAt,
    string? Kernel = null,
    string? Warning = null,
    bool CanCapture = false);

// Something an agent noticed, stored as an event of its container.
public sealed record AgentEvent(string Kind, string Level, string Message);

public sealed record ExitStatus(int? Code, int? Signal, double? StopSeconds);
