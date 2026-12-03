---
title: Secure Sounding
description: Protect the dashboard and the database, and understand what Sounding collects.
---

The dashboard has no built-in sign-in. Anyone who can reach it can view monitoring data and start packet captures.

## Protect the dashboard

> [!WARNING]
> Protect the dashboard’s port when you enable remote access. The [REST API](../reference/api.md) and the
> [read-only MCP tools](../ai-assistants/connect-an-ai-assistant.md) share that port.

- **Keep it private.** Publish it on `127.0.0.1`, as in the examples, and reach it over SSH or a VPN.
- **Or put it behind authentication.** Place it behind a reverse proxy that signs users in and encrypts the connection.
- **Never expose it directly to the internet.**
- **On Kubernetes, block it from other pods** with a NetworkPolicy, and open it with `kubectl port-forward`, or
  publish it through an authenticating proxy. See [security on Kubernetes](../deployment/kubernetes.md#security). The
  policy only works where the cluster enforces NetworkPolicies; check that yours does.

## Protect the OTLP port

Agents send their data to the dashboard's port `4318`, and ask it there for packet captures. The dashboard doesn't check
who sends: anyone who can reach that port can add data to the dashboard.

- **Open it only to the agents** and the collectors that send to the dashboard. Publish it on a network only they reach.
- **For encryption or keys,** put it behind a proxy or an OpenTelemetry Collector that terminates TLS and checks a
  header. The agent sends the headers and certificates you set; see [where the agent sends its data](../reference/configuration.md#destination).
- **On Kubernetes,** the sample's NetworkPolicy admits only namespaces labelled `sounding-agents=true`, on port `4318`
  only. See [security on Kubernetes](../deployment/kubernetes.md#security).

## Protect the database

- Only the dashboard connects to the database. Allow only the dashboard and your administrators to connect, with strong
  credentials and firewall rules.
- Keep the connection string out of source code and screenshots.
- Require encryption: see [protect the connection](set-up-the-database.md#protect-the-connection).

## Send Sounding's data to other tools

Anything you send to another tool leaves the scope of the dashboard's retention and access. The per-second samples
(`sounding.tick` log records) carry everything in [what Sounding collects](#know-what-sounding-collects), command lines
and addresses included; the events can include your applications' recent output. Filter the samples out of
every destination except the dashboard, as in
[use Sounding with your OpenTelemetry tools](opentelemetry-tools.md#the-dashboard-and-your-tools).

## Know what Sounding collects

| Data | Where you see it | Why it may be sensitive |
|---|---|---|
| Host and container names | Everywhere | Reveals your infrastructure. |
| Process names, command lines, and users | Process tables | Command lines can contain secrets passed as arguments. |
| Addresses, ports, and DNS names | Connections, DNS lookups, map | Reveals who your systems talk to. |
| Web addresses and request names | Connections, Requests | Paths can contain identifiers; Sounding leaves out query strings. |
| Recent output | Events | Your applications' output can contain secrets or personal data. |
| Packet captures | Packet capture | The first 128 bytes of each packet, which can include requests, queries, and passwords. |

## Grant extra access only where needed

For host network, disk, or GPU visibility, give the necessary access to one trusted monitored container per host.
Network inspection and access to other users' process details are per-container features: grant the relevant capability
only to containers that need it. Docker commonly grants `NET_RAW` by default. See
[show the host's network, disks, and GPUs](show-host-network-disk-and-gpu.md) and
[allow packet inspection and process details](allow-packet-inspection-and-process-details.md).

## Retention isn't a security boundary

Sounding keeps 24 hours of data by default, and the dashboard deletes what is older. While no dashboard runs, old data
remains; see [history](../concepts/samples-and-history.md#history). Copies made outside the database aren't deleted:
database backups and replicas, downloaded captures, and screenshots. Apply your own rules to those.

## Next steps

- [Upgrade Sounding](upgrade-sounding.md)
- [Set up the database](set-up-the-database.md)
- [Capture packets](../dashboard/capture-packets.md)
