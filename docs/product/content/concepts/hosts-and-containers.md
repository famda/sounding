---
title: Hosts, containers, and the fleet
description: The three dashboard levels, what keeps history together, and what each status means.
---

Your fleet can have plenty of spare CPU while one machine is overloaded. Start at **All hosts** to compare the
machines reporting to your Sounding deployment. Then open the busiest one: its host page shows what the whole
machine uses and how much of that comes from each monitored container. On Docker Desktop, the host is Docker's
Linux virtual machine.

When a container stands out, open it to compare its figures with its own limits as well as the host's capacity.
That distinction matters: a container can hit its CPU quota while the machine still has room. Look at its processes
or connections to narrow down what changed.

## Identity

**Names are labels; IDs keep history together.** If you restart a container named `web`, it normally keeps its ID
and its history. If you recreate it, the replacement can still be named `web`, but it normally has a new ID and
its own history. Reusing an ID for two running containers mixes their figures.

By default, the host ID is the machine's boot ID. A reboot changes it, so the machine appears as a new host.
To keep one history across reboots, give all agents on the machine the same fixed host ID, different from every
other machine's. For default names and overrides, see [names and identity settings](../reference/configuration.md#names-and-identity).
On Kubernetes, [node names and pod identity](kubernetes.md#hosts-and-containers) determine how hosts and containers
are grouped.

## Status

**Running** means the container reported recently, within 10 seconds by default. **Not reporting** means samples
stopped arriving, not necessarily that the application stopped. Its host or the connection to the dashboard might
be down instead. **Stopped** is different: the launcher reported that the application ended, and the dashboard
shows its exit code or signal when available.

Stopped containers are hidden after 2 minutes by default, containers that aren't reporting after 10 minutes, and
hosts that aren't reporting after an hour. Hiding doesn't delete history. See
[dashboard settings](../reference/configuration.md#what-the-dashboard-shows) to change these times or
[troubleshoot a container that stopped reporting](../troubleshooting/troubleshoot.md#a-container-shows-not-reporting).
