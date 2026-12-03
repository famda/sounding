---
title: Troubleshoot Sounding
description: Start with what the dashboard shows and check the part of Sounding that could cause it.
---

A working application doesn't mean its agent is reporting. Likewise, a container marked **Not reporting** may
still be serving requests. Start with what you see to find out which part to check first.

- [My container doesn't appear](#my-container-doesnt-appear)
- [A container shows Not reporting](#a-container-shows-not-reporting)
- [The dashboard is stale or reconnecting](#the-dashboard-shows-stale-data-or-reconnecting)
- [A chart is empty](#a-chart-is-empty-or-shows-not-available)
- [A host or container has the wrong identity](#a-host-appears-twice-or-under-the-wrong-name)
- [Connections, requests, or captures are missing](#connections-requests-or-captures-are-missing)
- [GPU data is missing](#gpu-data-is-missing)
- [Output or process details are missing](#output-or-process-details-are-missing)
- [Disk space looks wrong](#disk-space-looks-wrong)

## My container doesn't appear

First check that the image contains `/opt/sounding` and starts through `/opt/sounding/run`. See
[add the agent to your image](../deployment/docker-compose.md#1-add-the-agent-to-your-image). Then look at the
container's logs. The agent can report a problem there while the application continues running.

| What the log says | What to check first |
|---|---|
| `Not reporting:` | Read the reason after the message. If the destination is missing or invalid, check the [OTLP settings](../reference/configuration.md#destination). |
| `Sending samples failed:` | Check the destination address and the reason in the log. If sending directly to Sounding, use the dashboard's OTLP port, `4318`, not its web port. |
| `Keeping samples in memory until they can be sent` | Resolve the delivery problem first. The agent holds up to 15 minutes by default, then drops the oldest samples. |

From inside a container, `localhost` means that container. For a dashboard in the same Compose network, use
`http://dashboard:4318` if its service name is `dashboard`. For a collector, check that the collector receives
the data and [forwards Sounding's logs to the dashboard](../operate/opentelemetry-tools.md#the-dashboard-and-your-tools).
A `503` from the dashboard's OTLP receiver can mean PostgreSQL isn't ready or a write failed; check the dashboard's
readiness and database connection.

On Kubernetes, run `kubectl describe pod` for a `CreateContainerConfigError` and check for a missing
`sounding-agent` ConfigMap. If the pod runs but can't send, check
[whether its namespace can reach the dashboard](../deployment/kubernetes.md#let-the-namespace-reach-the-dashboard).
If delivery looks correct, check [platform requirements](../get-started/getting-started.md#requirements) and
synchronize machine clocks. Sounding doesn't store samples more than a minute in the future or older than its retention.

## A container shows Not reporting

By default, this means the dashboard went more than 10 seconds without a report. It doesn't tell you why.
Check whether the container is still running with `docker compose ps` or `kubectl get pods`. If it is,
check its agent logs and follow the delivery checks above.

If you intentionally sample less often, set `SOUNDING_STALE_AFTER_SECONDS` on the dashboard higher than the
sampling interval. For example, with `SOUNDING_INTERVAL_MILLISECONDS=15000`, use `SOUNDING_STALE_AFTER_SECONDS=20`.
After correcting the cause, open the container and check that its charts receive new samples.

## The dashboard shows Stale data or Reconnecting

**Connecting** or **Reconnecting** points to the connection from your browser. Check that you can reach the
dashboard and that the browser's connection to it stays open.

**Stale data** means the dashboard is reachable but has no fresh figures. Check the dashboard's `/readyz` on its web
port and its database connection. If the dashboard is ready, check that the agents are still sending. The last
figures stay on screen while the view recovers.

If the dashboard stops immediately on startup, read its error. A newer database schema needs a matching or newer
dashboard. A schema changed outside Sounding, or an unrelated `hosts` table in the database, can also stop startup.
Use a database dedicated to Sounding; don't delete tables to make the error go away.

## A chart is empty or shows Not available

Give a newly started container time to report. Rates need two samples, and filesystem scans pause for 30 seconds
between runs. A disk space figure can take longer to appear, and a growth estimate needs a few minutes.
If you see **History unavailable**, select **Retry history**. Live figures can continue to arrive.

If only host network, disk, or GPU figures are missing, check that at least one container on the host still has
`SOUNDING_SAMPLE_HOST=true` and that an agent has [access to the host resources](../operate/show-host-network-disk-and-gpu.md)
you want to see. Some figures depend on the kernel, hardware, or container permissions.
**Not available** means no measurement, not zero.

## A host appears twice, or under the wrong name

If a host appears twice after a reboot, its boot ID changed. Give every agent on that machine the same fixed
`SOUNDING_HOST_ID`, different from every other machine's, to keep one identity across reboots. If only the label
is wrong, set `SOUNDING_HOST_DISPLAY_NAME` instead.

Docker's default network may leave a container showing its ID. Give it a `SOUNDING_DISPLAY_NAME` or attach it
to a user-defined network. If two containers' figures are mixed, check that they have different IDs, not just
different display names. See [names and identity settings](../reference/configuration.md#names-and-identity).

## Connections, requests, or captures are missing

Reading traffic to measure requests isn't the same as the dashboard asking the agent for a capture file.
Use the message in the relevant panel to choose which path to check.

| What you see | Check first |
|---|---|
| The Network page says **Packet capture is off** | The agent can't read packets. Check [packet inspection access](../operate/allow-packet-inspection-and-process-details.md#network-traffic), including `NET_RAW`. |
| Connections have traffic, but **Requests** is empty | Check for encrypted traffic, such as HTTPS, or a protocol Sounding doesn't decode. See [supported protocols](../dashboard/investigate-network.md#supported-protocols). |
| The **Packet capture** panel says the agent can't reach the dashboard for captures | This is the capture route, not necessarily a failure to report samples. Check that the agent can reach the dashboard's OTLP port. |

If the agent sends samples through a collector or over gRPC, set `SOUNDING_DASHBOARD_URL` on the agent to the
dashboard's OTLP address, such as `http://sounding-dashboard:4318`. It must reach that address directly for
captures; sending samples successfully to the collector doesn't check this route. If a capture can start but
later fails, see [capture troubleshooting](../dashboard/capture-packets.md#if-a-capture-fails).

## GPU data is missing

If the host's **GPU** page shows no cards, check that it has an NVIDIA GPU, its driver, and the NVIDIA Container
Toolkit. Give a monitored container access to the GPU and check that `nvidia-smi` works inside it:

```sh
docker compose exec your-app nvidia-smi
```

If the card appears but a container shows no GPU use, confirm the application uses CUDA, not OpenGL or Vulkan,
and runs through the Sounding launcher. Another tool using `CUDA_INJECTION64_PATH`, such as a profiler, prevents
Sounding from measuring. If the CUDA programs run as a different user, make sure they can write to
`/tmp/gpu-meter`, or the configured GPU meter path. See [monitor NVIDIA GPUs](../dashboard/monitor-gpus.md).

## Output or process details are missing

If **Latest output** is empty, check whether the container runs with a terminal (`docker run -t` or `tty: true`
in Compose), or runs the agent without an application. Sounding doesn't read output from a terminal.

A dash in only some process cells can mean the process runs as another user. See
[access to other users' process details](../operate/allow-packet-inspection-and-process-details.md#other-users-processes).

## Disk space looks wrong

Sounding counts the container's image files and what it wrote, excluding mounted volumes. Docker's size usually
counts only what the container wrote. Containers sharing one image each count its files, so their totals can add
up to more than the disk.

If space is still taken after deleting files, look at **Deleted but still open**. The disk can't reclaim that
space until the program closes the file. See [investigate disk activity](../dashboard/investigate-disk.md).

## Get more detail from the agent

For startup and recovery messages, set the agent's log level on the monitored container:

```yaml title="compose.yaml (service excerpt)"
environment:
  SOUNDING_LOGGING__LOGLEVEL__DEFAULT: Information
```

Then recreate the service and read its logs. Replace `your-app` with your service name:

```sh
docker compose up -d your-app
docker compose logs your-app
```

Check the logs for anything sensitive before sharing them.

## Still stuck?

Check the [FAQ](faq.md). If you open an issue, describe what you expected to see, what the dashboard or container
showed instead, and include the relevant log lines after checking them for sensitive information.
