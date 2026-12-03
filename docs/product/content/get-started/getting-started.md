---
title: Getting started
description: Choose a demo or deployment guide and check what you need to run Sounding.
---

Start with one container. Once it reports, you can compare its CPU and memory use with its limits, then look at
the processes behind those numbers. It's easier to see what Sounding adds with one service you recognize than
with a whole fleet at once.

## Choose where to start

If you're curious but don't want to change an application yet, [try the Docker demo](docker-demo.md). A client
calls a web server, so you have traffic to follow as soon as the dashboard opens. The
[Kubernetes demo](kubernetes-demo.md) lets you follow the same kind of traffic as pods come and go.

If you're ready to monitor your own application, pick a service whose normal activity you know. Follow the
guide for [Docker Compose](../deployment/docker-compose.md), [Kubernetes](../deployment/kubernetes.md), or
[Aspire](../deployment/aspire.md), then send it a request or run a small job while you watch its live figures.

Already have somewhere to send telemetry? [Use your OpenTelemetry tools](../operate/opentelemetry-tools.md)
to see which metrics and events you can use there, with or without Sounding's own dashboard.

## Requirements

Run the agent in each container you want to monitor. All paths require **x86-64 or ARM64 Linux containers with
cgroup v2**, as on current Linux distributions and Docker Desktop. Debian, Alpine, BusyBox, and distroless images
can all run the agent. Supported runtimes are Docker Engine with Compose v2, Docker Desktop, and Kubernetes with
containerd. Podman and 32-bit ARM aren't supported.

If you're using the **Sounding dashboard**, it needs **PostgreSQL 14 or later** and a current browser. The setup guides
include a database or show you how to connect to [one you already have](../operate/set-up-the-database.md). Agents
sending directly to the dashboard must reach its OTLP port, `4318`. If you're sending only to your own tools, you
need an OTLP destination but neither the Sounding dashboard nor its database.

### Optional access

Start with the access your container already has. If a figure you need is missing, use this table to find the
specific access it requires.

| What you want to see | What to set up |
|---|---|
| Host interfaces and other disks | [Read-only host mounts](../operate/show-host-network-disk-and-gpu.md) |
| NVIDIA cards and CUDA activity | [GPU access](../dashboard/monitor-gpus.md) |
| Decoded requests, DNS lookups, and packet captures | [`NET_RAW` for packet inspection](../operate/allow-packet-inspection-and-process-details.md#network-traffic) |
| Details of other users' processes | [Root and `SYS_PTRACE`](../operate/allow-packet-inspection-and-process-details.md) |

Without that access, the rest of the agent works. **Not available** means Sounding couldn't read the figure,
not that it measured zero.

Once one container reports, [add more containers or hosts](monitor-containers-and-hosts.md).
