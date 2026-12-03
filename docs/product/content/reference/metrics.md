---
title: Metrics
description: What the dashboard's figures mean and which OpenTelemetry gauges report them.
---

A container can be throttled while its host still has spare CPU. To tell which is happening, you need to know
whether a figure describes the container, its limit, or the whole host. This page puts the dashboard meaning and
the corresponding OpenTelemetry gauge together, so you can answer the same question in either place.

Some views, such as individual connections and process history, use the full samples and have no single gauge.

Jump to [CPU](#cpu), [memory](#memory), [GPU](#gpu), [disk](#disk-and-filesystem), [network](#network),
[processes](#processes), or [events and logs](#events-and-logs).

## Reading the numbers

Start by checking the scope. A host figure covers the whole machine, including containers without Sounding.
On the dashboard, **Containers** adds up the monitored containers; **Other** is whatever the host uses outside that
total. When looking at limits, remember that a container's limit is what it may use, not what's reserved for it.
See [limits and capacity](../concepts/limits-and-capacity.md).

Check whether you're looking at a rate or a total before drawing a conclusion. A host with 50 interface errors
may have seen all 50 days ago, while a rising count points to something happening now. Most rates compare samples
and are per second. Check the unit: disk growth is in bytes per hour.

Pressure measures how much time work spent waiting, not how much of a resource it used. **Some** means at least
one task was waiting for CPU, memory, or I/O; **full** means all active work was stalled. Host CPU reports **some**
only. If the dashboard shows a dash, **Not available**, or a gap, don't read it as zero. Sounding leaves unreadable
values out of the gauges too. See [missing values](../concepts/samples-and-history.md#missing-values).

### Using the OpenTelemetry names

Look up a figure by topic below, then use its gauge name in your query. Units follow [UCUM](https://ucum.org/):
`By` is bytes, `{cpu}` is cores, and `Cel` is degrees Celsius. Percentage gauges are ratios, so `0.25` is 25%.
Check the meaning before converting a value with unit `1`: an OOM score uses that unit but isn't a percentage.

Gauge names start with `sounding.`. For example, `container.cpu.usage` means `sounding.container.cpu.usage`.
When a row shares a stem, append each suffix separately: `host.load.` + `1m`, `5m`, `15m` gives three gauges,
starting with `sounding.host.load.1m`. The shared host and container network table gives its own prefixes.

The [resource attributes](../operate/opentelemetry-tools.md#what-the-agent-sends) identify the reporting container and
host. Don't sum repeated host figures across agents: select one reporting container per host for the measurement
you need, using `host.id` to group hosts. Different agents may have access to different host details.

Per-device and per-process gauges use the attributes listed with their tables. Series stop when they leave the
sample. The sampler lists up to 100 processes, 100 request groups, 512 peers, 200 DNS lookups, and 200 listeners.
The exporter bounds series per gauge as well: for example, up to 256 interfaces, 64 disks or other devices of a kind,
and 1,024 CPU cores. If a gauge exceeds its series limit, additional combinations share a series marked
`otel.metric.overflow=true`. See [how to send and filter these gauges](../operate/opentelemetry-tools.md).

## CPU

One core in use means one logical core busy for the whole interval. If the host has room but a container's
throttled time climbs, check its CPU quota. If the workload waits but throttling stays low, look at CPU pressure
on the host for signs that other work is competing with it.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `container.cpu.` + `usage`, `limit` | `{cpu}` | Container CPU in use and CPU quota |
| `container.cpu.host_utilization` | `1` | Container CPU as a share of the host |
| `container.cpu.throttled` | `1` | Share of quota periods throttled |
| `container.cpu.throttled.time.rate` | `ms/s` | Time throttled. Can exceed 1,000 ms/s when work is held back on several cores. |
| `container.cpu.throttled.periods` | `{period}` | Total quota periods throttled |
| `container.` + `tasks`, `tasks.limit` | `{task}` | Container tasks (processes plus threads) and their limit |
| `container.tasks.started.rate` | `{task}/s` | Container tasks started |
| `host.cpu.logical_count` | `{cpu}` | Host logical CPU count |
| `host.cpu.utilization` | `1` | Host CPU use |
| `host.cpu.core.utilization` | `1` | Host CPU use per core, by `cpu.logical_number` |
| `host.cpu.mode.utilization` | `1` | Host time by `cpu.mode`: `user`, `nice`, `system`, `iowait`, `interrupt`, `softirq`, `steal` |
| `host.load.` + `1m`, `5m`, `15m` | `{process}` | Host load average over 1, 5, and 15 minutes. Compare with the core count, not a percentage. |
| `host.processes.` + `running`, `blocked` | `{process}` | Host tasks running or ready, and tasks blocked on I/O |
| `host.processes.started.rate` | `{process}/s` | Host processes started |
| `host.context_switches.rate` | `{switch}/s` | Host context switches |
| `host.uptime` | `s` | Host uptime |
| `host.` + `temperature`, `temperature.high`, `temperature.critical` | `Cel` | Sensor reading and high or critical thresholds, by `sounding.sensor.source` and `sounding.sensor.label` |
| `container.pressure`, `host.pressure` | `1` | Pressure, by `sounding.pressure.resource` (`cpu`, `memory`, `io`) and `sounding.pressure.stall` (`some`, `full`) |

The dashboard also shows allowed cores. The CPU quota and the set of cores a container may run on are independent.
Throttling applies per scheduling period, so bursts can hit the quota even when average CPU use is below it.

## Memory

Container **In use** excludes inactive page cache; **With reclaimable cache** includes it. The limit counts that
cache too. If only the second line grows, check whether the extra memory is file cache before assuming a leak.
On a host, **Available** is what new work can use, including cache the kernel can free.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `container.memory.` + `current`, `usage`, `limit`, `peak` | `By` | Container in use, including or excluding inactive cache as described above; limit and peak |
| `container.memory.` + `anon`, `file`, `kernel`, `shmem`, `sock` | `By` | Program data (anonymous memory), file cache, kernel memory, shared memory, and socket buffers. The categories can overlap. |
| `container.memory.` + `inactive_file`, `dirty`, `writeback` | `By` | Inactive file cache, dirty data waiting to be written, and data being written |
| `container.memory.swap` | `By` | Container swap in use |
| `container.memory.` + `major_faults.rate`, `refaults.rate` | `{fault}/s` | Pages read from disk and pages read again after eviction |
| `container.memory.` + `reclaim.scanned.rate`, `reclaimed.rate` | `By/s` | Memory checked by the kernel for reclaim and memory freed |
| `container.memory.events` | `{event}` | Totals by `sounding.memory.event`: above soft limit (`high`), at the hard limit (`max`), out of memory (`oom`), and OOM kills (`oom_kill`) |
| `host.memory.` + `limit`, `usage`, `available`, `cached` | `By` | Host capacity, in use, available, and cache |
| `host.memory.utilization` | `1` | Host memory used as a share of capacity |
| `host.memory.swap.` + `limit`, `usage` | `By` | Host swap capacity and in use |
| `host.memory.swap.` + `in.rate`, `out.rate` | `By/s` | Host swap reads and writes |
| `host.memory.major_faults.rate` | `{fault}/s` | Host pages read from disk |
| `host.memory.` + `dirty`, `writeback` | `By` | Host dirty data waiting to be written and data being written |
| `host.memory.` + `committed`, `commit_limit` | `By` | Host memory promised to processes and its limit |
| `host.memory.slab.` + `reclaimable`, `unreclaimable` | `By` | Reclaimable and unreclaimable kernel caches (slab) |
| `host.memory.` + `reclaim.scanned.rate`, `reclaimed.rate` | `By/s` | Host memory checked for reclaim and memory freed |

Check [memory pressure](#cpu) alongside swap and reclaim. Steady growth in anonymous memory can point to a leak;
growth in file cache alone isn't the same thing. See [investigate memory](../dashboard/investigate-memory.md).

## GPU

Read **Compute** and **VRAM** together. Compute is the share of time the GPU ran work, not the share of the chip
it used. A container can use little compute while still holding a large model in GPU memory. Per-container figures
cover CUDA work, and kernel times can add up to more than 100% when GPU work overlaps.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `container.gpu.utilization` | `1` | Container compute time as a share of the interval |
| `container.gpu.memory.` + `usage`, `peak` | `By` | Container GPU memory allocated and its peak |
| `container.gpu.allocation_failures` | `{failure}` | Total failed GPU memory allocations |
| `container.gpu.device.utilization` | `1` | Per-device compute time |
| `container.gpu.device.memory.usage` | `By` | Per-device GPU memory allocated |
| `container.gpu.device.` + `host_to_device.rate`, `device_to_host.rate` | `By/s` | Per-device copies to GPU and to host |
| `container.gpu.device.launches.rate` | `{launch}/s` | Per-device kernel launches |
| `container.gpu.device.kernel.duration` | `us` | Per-device average kernel runtime |
| `container.gpu.kernel.utilization` | `1` | Share of time per GPU kernel name |
| `container.gpu.kernel.launches.rate` | `{launch}/s` | Launches per GPU kernel name |
| `container.gpu.kernel.duration` | `us` | Average runtime per GPU kernel name |
| `host.gpu.` + `utilization`, `memory_controller.utilization`, `memory.utilization` | `1` | Host card compute, memory controller busy time, and share of GPU memory used |
| `host.gpu.memory.` + `limit`, `usage` | `By` | Host card GPU memory capacity and in use |
| `host.gpu.` + `temperature`, `temperature.headroom` | `Cel` | Card temperature and headroom before the card slows down |
| `host.gpu.power.` + `draw`, `limit` | `W` | Card power draw and power limit |
| `host.gpu.fan.speed` | `1` | Fan speed as a share of maximum |
| `host.gpu.clock.` + `sm`, `sm.max`, `memory`, `memory.max` | `MHz` | Current and maximum card and memory clocks |
| `host.gpu.pcie.generation` | `1` | PCIe link generation |
| `host.gpu.pcie.width` | `{lane}` | PCIe link width |
| `host.gpu.` + `encoder.utilization`, `decoder.utilization` | `1` | Video encoder and decoder busy time |
| `host.gpu.ecc.` + `corrected`, `uncorrected` | `{error}` | Total corrected and uncorrected GPU memory errors |

Per-device gauges use `hw.id` (usually the PCI bus ID). Host card gauges also use `hw.name`. Per-kernel gauges
use `sounding.gpu.kernel`. The dashboard also shows energy over the selected range, performance state, and
why the clocks are limited. See [monitor NVIDIA GPUs](../dashboard/monitor-gpus.md).

## Disk and filesystem

Host and container disk traffic are counted differently: compare trends, not exact amounts. Many small operations
can overload a disk even when throughput is low. Use latency and [I/O pressure](#cpu) alongside busy time. Busy time
near 100% means the disk was continuously active, not necessarily that it reached maximum throughput.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `container.disk.` + `read.rate`, `write.rate` | `By/s` | Container read and write throughput |
| `container.disk.` + `usage`, `free` | `By` | Size of the container's own files (including image files), and free space where they're stored |
| `container.disk.growth.rate` | `By/h` | Growth of container files. It takes several measurements to estimate. |
| `container.files` | `{file}` | Number of files in the container, excluding mounts |
| `container.open_files` | `{file}` | Container open files (includes handles such as sockets) |
| `container.open_files.uncounted` | `{process}` | Container processes whose open files couldn't be counted |
| `host.disk.` + `read.rate`, `write.rate` | `By/s` | Host read and write throughput |
| `host.` + `open_files`, `open_files.limit` | `{file}` | Host open files and limit |
| `container.disk.device.` + `read.rate`, `write.rate` | `By/s` | Container per-device read and write throughput |
| `container.disk.device.` + `read.ops.rate`, `write.ops.rate` | `{operation}/s` | Container per-device read and write operations |
| `host.disk.device.` + `read.rate`, `write.rate` | `By/s` | Host per-device read and write throughput |
| `host.disk.device.` + `read.ops.rate`, `write.ops.rate` | `{operation}/s` | Host per-device read and write operations |
| `host.disk.device.utilization` | `1` | Host per-device busy time |
| `host.disk.device.` + `read.latency`, `write.latency` | `ms` | Host per-device average read and write latency |
| `host.disk.device.queue_depth` | `{request}` | Host per-device queue depth |
| `container.filesystem.` + `limit`, `usage`, `free` | `By` | Container mount size, used, and free |
| `container.filesystem.` + `inodes`, `inodes.free` | `{inode}` | Container mount total and free inodes |
| `host.filesystem.` + `limit`, `usage`, `free` | `By` | Host volume size, used, and free |
| `host.filesystem.utilization` | `1` | Host volume used as a share of capacity |
| `host.filesystem.` + `inodes`, `inodes.free` | `{inode}` | Host volume total and free inodes |

Disk device gauges use `system.device`. Filesystem gauges use `system.filesystem.mountpoint`, `system.device`,
and `system.filesystem.type` when known. A filesystem can run out of inodes before it runs out of bytes.

The dashboard also estimates time until a disk fills and lists the largest files, growing folders, and deleted
files still held open. The latter don't free space until the process closes them. See
[investigate disk activity](../dashboard/investigate-disk.md).

## Network

Start with traffic totals to see how much data moved. Then look at peers or decoded requests to see where it went
and whether replies got slower. A call between two containers can appear in both containers' figures without
crossing a machine's external interface. The host excludes internal interfaces such as Docker bridges and needs
an agent that can [read its interfaces](../operate/show-host-network-disk-and-gpu.md).

### Host and container network gauges

Add either `sounding.container.network.` or `sounding.host.network.` to each suffix below. Per-interface gauges
use `network.interface.name`.

| Network suffix | Unit | Meaning |
|---|---|---|
| `receive.rate`, `transmit.rate` | `By/s` | Total throughput in and out across interfaces |
| `interface.` + `receive.rate`, `transmit.rate` | `By/s` | Per-interface throughput in and out |
| `interface.` + `receive.packets.rate`, `transmit.packets.rate` | `{packet}/s` | Per-interface packet rates in and out |
| `interface.` + `receive`, `transmit` | `By` | Per-interface total bytes in and out |
| `interface.errors` | `{error}` | Per-interface total errors |
| `interface.drops` | `{packet}` | Per-interface total dropped packets |
| `tcp.` + `retransmits.rate`, `resets_sent.rate` | `{segment}/s` | TCP segments sent again and resets sent |
| `tcp.` + `failed_connects.rate`, `listen_drops.rate` | `{connection}/s` | TCP failed connections and attempts dropped when the listen queue is full |
| `tcp.` + `active_opens.rate`, `passive_opens.rate` | `{connection}/s` | TCP opened and accepted connections |
| `tcp.established` | `{connection}` | Established TCP connections |
| `udp.` + `receive_errors.rate`, `buffer_errors.rate`, `no_port.rate` | `{datagram}/s` | UDP receive errors, full receive buffers, and ports without a listener |
| `conntrack.` + `entries`, `limit` | `{entry}` | Tracked connections and their limit. A full table can block new connections. |

### Container connections and DNS

The traffic gauge splits data by `sounding.network.scope` and `network.io.direction`. Scope `network` is the part
of `internal` on the same networks; don't add them together. The other scope is `internet`. Direction is `receive`
or `transmit`.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `container.network.traffic.rate` | `By/s` | Traffic by scope and direction |
| `container.network.connections` | `{connection}` | Open connections |
| `container.network.sockets` | `{socket}` | Sockets by `network.connection.state`, such as `ESTABLISHED` or `TIME_WAIT` |
| `container.network.listen_backlog.limit` | `{connection}` | Kernel limit on connections waiting to be accepted |
| `container.network.ephemeral_ports.` + `usage`, `limit` | `{port}` | Local ports in use and available range for the busiest `network.peer.address`. New connections fail if it runs out. |
| `container.network.ephemeral_ports.utilization` | `1` | Share of that port range in use |
| `container.network.untracked.` + `receive.rate`, `transmit.rate` | `By/s` | Traffic rate for connections beyond the tracked list |
| `container.network.untracked.` + `receive`, `transmit` | `By` | Total traffic for connections beyond the tracked list |
| `container.dns.` + `lookups.rate`, `failures.rate` | `{lookup}/s` | DNS requests and failed requests |
| `container.dns.reply.duration` | `ms` | Average DNS reply time |
| `dns.lookup.duration` | `ms` | Individual lookup time, by `dns.question.name` and `sounding.dns.result` |

The dashboard also shows per-connection details, such as handshake time, round trip, delivery rate, queued data,
retransmits, and first and last seen. A growing `CLOSE_WAIT` count can indicate a program not closing connections
that the other side already closed.

### Requests, peers and listeners

Request gauges cover the last minute of [decoded requests](../dashboard/investigate-network.md#supported-protocols).
They carry `network.protocol.name`, `sounding.request.role` (`client` or `server`), `network.peer.address`,
`network.peer.port`, `sounding.request.operation`, and, when known, `sounding.peer.name` and `process.executable.name`.

HTTP counts 5xx replies as errors, not 4xx. Mail and FTP count both; databases and brokers count their own error
replies. Requests without a reply have no response time.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `request.` + `rate`, `errors.rate` | `{request}/s` | Requests and errors per second |
| `request.duration.` + `p50`, `p95` | `ms` | Median and 95th percentile response time |
| `request.size`, `response.size` | `By` | Average request and response size |
| `request.per_connection` | `{request}` | Decoded requests per observed connection in the window, not per newly opened connection |
| `peer.traffic.rate` | `By/s` | Peer throughput |
| `peer.traffic` | `By` | Peer traffic total |
| `listener.accept_queue` | `{connection}` | Connections waiting for a program to accept them |
| `listener.` + `clients`, `clients.internet`, `clients.host` | `{client}` | Clients in the last hour: all, from the internet, and from the host |

Peers use `network.transport`, `network.peer.address` (`*` for the internet), `network.peer.port`,
`sounding.peer.inbound`, `sounding.peer.internet`, and, when known, `sounding.peer.name`. Listeners use
`network.transport`, `network.local.address`, `network.local.port`, and, when known, `process.executable.name`.

## Processes

When a container's memory climbs, compare its processes to see whether one accounts for the growth. Resident
memory counts a shared page for every process using it. If that makes several processes look large, compare
their proportional share instead, where available.

Process gauges use `process.pid`, `process.executable.name`, and `process.owner` when known. Busy thread gauges
instead use `process.pid`, `process.executable.name`, `thread.id`, and `thread.name`.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `process.cpu.usage` | `{cpu}` | CPU in use now |
| `process.cpu.time` | `s` | Total CPU time |
| `process.cpu.wait.rate` | `ms/s` | Time ready and waiting for CPU |
| `process.context_switches.` + `voluntary.rate`, `involuntary.rate` | `{switch}/s` | Voluntary and involuntary context switches |
| `process.threads` | `{thread}` | Thread count |
| `process.memory.` + `usage`, `pss` | `By` | Resident memory (RSS) and memory with shared pages divided among processes (PSS) |
| `process.memory.` + `anon`, `file`, `shmem`, `swap` | `By` | Program data, code and file pages, shared memory, and swap |
| `process.oom_score` | `1` | OOM score: how likely the kernel is to kill the process, from 0 to 1,000 |
| `process.disk.` + `read.rate`, `write.rate` | `By/s` | Read and write throughput |
| `process.disk.` + `read`, `write` | `By` | Total bytes read and written |
| `process.` + `open_files`, `open_files.limit` | `{file}` | Open files and limit |
| `process.connections` | `{connection}` | Open connections |
| `process.gpu.utilization` | `1` | GPU compute |
| `process.gpu.memory.` + `usage`, `peak` | `By` | GPU memory in use and peak |
| `thread.cpu.usage` | `{cpu}` | CPU in use per busy thread |

The dashboard adds full commands, process state and permissions, listening ports, and averages, peaks, and growth
over the selected time range. See [processes, events, and output](../dashboard/processes-events-and-output.md).

## Events and logs

When a chart changes suddenly, look at events around the same time. An event tells you what happened, such as a
restart. The output gauges can point you to a noisy period, but they count lines rather than show what those
lines said.

| Gauge suffix | Unit | Meaning |
|---|---|---|
| `container.logs.` + `lines.rate`, `errors.rate`, `warnings.rate` | `{line}/s` | Output lines, including lines that look like errors or warnings |
| `container.logs.bytes.rate` | `By/s` | Output bytes |

[Events](events.md) are log records, not gauges. The dashboard can show recent output for containers without a
terminal. Its out-of-memory event identifies the likely victim from the processes that disappeared; the attribution
isn't certain.
