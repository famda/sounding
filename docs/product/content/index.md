---
title: What is Sounding?
description: Sounding shows what your Docker containers and their hosts are doing, live and for the last 24 hours, in one dashboard.
---

A sounding is how sailors learned what lay beneath the hull: lower a weighted line, or send a ping and listen for
the echo. Sounding brings that same idea to your containers, revealing what's happening beneath the surface.

Sounding shows CPU, memory, disk, network, and GPU activity across your monitored containers and their hosts. Open
a host to compare its containers, then select a container to see which processes are busy now or what changed in
the last 24 hours.

## Where to start

- **Want to see it work first?** [Try the Docker demo](get-started/docker-demo.md). A client calls a web server;
  you follow the traffic without changing your own application.
- **Ready to monitor your application?** [Get your first container reporting](deployment/docker-compose.md).
  Keep your existing application and add Sounding to its image.
- **Running Kubernetes?** [Try the Kubernetes demo](get-started/kubernetes-demo.md), then [set up Sounding on Kubernetes](deployment/kubernetes.md).
- **Want to ask an assistant what's wrong?** [Connect an AI assistant](ai-assistants/connect-an-ai-assistant.md).
  Once Sounding is running, your AI assistant of choice answers from your monitoring data, with evidence.

Not sure which fits, or whether your setup can run Sounding? [Getting started](get-started/getting-started.md) compares
the paths and lists the requirements.

![Agents inside your containers send their figures over OTLP to the dashboard, which keeps them in PostgreSQL and shows every host and container in your browser.](../assets/how-it-works.svg)

## How it works

1. **You run the Sounding agent in each container you want to monitor.** The launcher starts the agent and
   runs your application with its existing command.
2. **Every agent reports to the dashboard** over OTLP, the OpenTelemetry protocol. The dashboard can run anywhere your
   containers can reach.
3. **The dashboard keeps the data in a PostgreSQL database** that you provide, and shows every host and container in
   your browser, updating every second.

There's no sidecar to deploy, and Sounding doesn't need the Docker socket. The agents send monitoring data only to the
destination you set: your dashboard, or a collector you run.

Each container you want to monitor needs the agent; adding it to one doesn't automatically monitor the others.
Some host and network details need extra access. See [requirements](get-started/getting-started.md#optional-access).

## What you can see

Sounding adds deeper Linux runtime metrics to the monitoring you already use. Its [metrics](reference/metrics.md)
go beyond host and container totals: they show resource limits and pressure alongside usage, with detail down to
individual processes and threads. With packet inspection enabled, Sounding also measures traffic by peer and
request activity by operation for supported protocols.

Sounding focuses on the layer between host monitoring and application instrumentation: the running container.
The agent measures what the workload does from inside the container, without relying on what the application
reports. That gives you a consistent way to compare workloads across languages and runtimes, even when they
emit no metrics of their own.

Run the agent in the containers you choose, without modifying application code or deploying a node-wide agent
for basic container monitoring. Send metrics and events over OTLP to
[your existing OpenTelemetry stack](operate/opentelemetry-tools.md#your-tools-only), or explore the data in
Sounding's own dashboard. You don't need to run the dashboard or its database to collect and use the metrics.

## Supported platforms

| Platform | Start here |
|---|---|
| **Docker Compose** on Linux, or **Docker Desktop** | [Set up Sounding with Docker Compose](deployment/docker-compose.md) |
| **Kubernetes** | [Set up Sounding on Kubernetes](deployment/kubernetes.md) |
| **Aspire** | [Set up Sounding with Aspire](deployment/aspire.md) |

Sounding needs **x86-64 or ARM64** Linux containers using **cgroup v2**, and PostgreSQL 14 or later. Podman isn't
supported yet. See [requirements](get-started/getting-started.md#requirements).

## Next steps

- **Already seeing figures?** [Find your way around the dashboard](dashboard/find-your-way-around.md).
- **Scale across services and machines:** [Monitor containers and hosts](get-started/monitor-containers-and-hosts.md).
- **Prefer to ask a question?** [Connect an AI assistant](ai-assistants/connect-an-ai-assistant.md) to investigate
  the data with read-only tools.
