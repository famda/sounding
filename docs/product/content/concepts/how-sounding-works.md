---
title: How Sounding works
description: What the agent measures, where it sends the data, and what the dashboard keeps.
---

Your web service slows down, but its host still has spare CPU. Is the container hitting its own limit? Sounding
lets you compare the container with its host, then look at which processes were busy or which requests were slow.
You can watch it live or go back to the time the slowdown happened.

![Agents inside your containers send data over OTLP to the dashboard, which stores it in PostgreSQL and shows it in your browser.](../../assets/how-it-works.svg)

## The agent

When your container starts, Sounding's launcher runs your application and the agent side by side. Your application
keeps its existing user and command, and the launcher passes through its signals, exit code, and output. The agent
runs inside the container, so its resource use counts toward that container's limits.

The agent measures most figures once a second: CPU, memory, disk, network, processes, and GPU activity where
available. It also notes events such as a new port opening or an out-of-memory kill. That gives you something to
compare with a spike or a sudden drop in a chart.

The agent reports host figures too. If several agents report on the same host, the dashboard keeps one copy of each
host measurement. Disk space might come from one container and GPU figures from another, depending on what each can
read. If a source stops reporting, another agent with the same access can take over.

## The dashboard

Agents send samples over OTLP, the [OpenTelemetry](https://opentelemetry.io/) protocol. The dashboard receives them
on port `4318`, writes them to PostgreSQL, and pushes new figures to your browser on a separate port. If you noticed
the slowdown a few minutes late, switch the chart to **5m** and look at the container's figures around that time.

The application doesn't depend on monitoring. If the agent can't run, the application still runs. If the agent
can't deliver samples, it keeps measuring and holds up to 15 minutes of samples in memory by default. It sends
them when it can; a longer outage can leave a gap in the chart. See [samples and history](samples-and-history.md).

## The database

Only the dashboard connects to PostgreSQL. That's why you can restart the dashboard or run several replicas
without giving each one its own history. The dashboard also creates and updates its tables and removes old data,
keeping 24 hours of history by default. It doesn't remove old data while no dashboard is running.
See [set up the database](../operate/set-up-the-database.md).

## What Sounding can see

The host total covers the whole machine, including the system and containers without an agent. To see an individual
container's activity, though, that container needs its own agent. This is why the monitored containers can add up
to less CPU use than you see on the host. See [hosts, containers, and the fleet](hosts-and-containers.md).

The agent can only read what Linux makes available inside the container. Host network interfaces and some process
details need [extra access](../get-started/getting-started.md#optional-access). **Not available** means Sounding
couldn't read a value, not that it measured zero. Network telemetry can also reveal who a container talks to and
which requests it makes; see [what Sounding collects](../operate/secure-sounding.md#know-what-sounding-collects).

## Use another destination

If you already use an OpenTelemetry Collector, you can send the agent's metrics and events to your existing tools.
You can do this with or without the Sounding dashboard. Keep the dashboard if you want to explore the full samples,
including individual connections and process history. See [use Sounding with your OpenTelemetry tools](../operate/opentelemetry-tools.md).
