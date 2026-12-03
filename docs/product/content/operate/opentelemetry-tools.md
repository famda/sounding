---
title: Use Sounding with your OpenTelemetry tools
description: Send Sounding metrics and events to an OTLP receiver, with or without the Sounding dashboard.
---

If you already watch application logs or metrics in another tool, you can add Sounding's measurements there too.
For example, chart a container's CPU next to your application's request rate. Keep the Sounding dashboard if
you also want to open that container's process history or see which peers it talked to.

A collector lets you do both: route complete samples to Sounding and keep only metrics and events in your other tools.
Without the dashboard or PostgreSQL, [send to your tools only](#your-tools-only). To use Sounding's dashboard alone,
follow the [Compose](../deployment/docker-compose.md), [Kubernetes](../deployment/kubernetes.md), or
[Aspire](../deployment/aspire.md) guide; you don't need a collector.

![Sounding agents send data to a collector. The collector routes complete samples to Sounding and metrics and events to other observability tools.](../../assets/opentelemetry-tools.svg)

## The dashboard and your tools

1. **Point the agents at the collector.** If the application already sets `OTEL_EXPORTER_OTLP_ENDPOINT` to the
   collector, leave `SOUNDING_OTLP_ENDPOINT` unset to reuse the OpenTelemetry settings. Otherwise, set
   `SOUNDING_OTLP_ENDPOINT` to the collector. Don't point the application's `OTEL_EXPORTER_OTLP_*` settings at
   Sounding's dashboard: the application uses them to send its own telemetry.
2. **Keep a direct route for captures.** Set `SOUNDING_DASHBOARD_URL` to the dashboard's OTLP address, such as
   `http://sounding-dashboard:4318`. Capture requests and files don't go through the collector. The agent uses the
   logs destination's headers and certificates on that route too. See [destination settings](../reference/configuration.md#destination).
3. **Route the data.** Send the Sounding logs to the dashboard, and export metrics and events to your tools. Don't
   forward `sounding.tick` records to other destinations: they carry sensitive details such as full command lines.

Merge this fragment into a collector configuration that already defines an `otlp` receiver and an exporter for
your tools. Replace `<your-exporter>` with that exporter's name. Use a distribution that includes the
[filter processor](https://github.com/open-telemetry/opentelemetry-collector-contrib/tree/main/processor/filterprocessor),
such as OpenTelemetry Collector Contrib.

```yaml title="Collector configuration (fragment)"
processors:
  batch: {}
  filter/no-samples:
    logs:
      log_record: ['log.event_name == "sounding.tick"']
  filter/sounding-only:
    logs:
      log_record: ['resource.attributes["service.name"] != "sounding-agent"']
exporters:
  otlphttp/sounding:
    endpoint: http://sounding-dashboard:4318
service:
  pipelines:
    logs/sounding: {receivers: [otlp], processors: [filter/sounding-only, batch], exporters: [otlphttp/sounding]}
    logs/vendor: {receivers: [otlp], processors: [filter/no-samples, batch], exporters: [<your-exporter>]}
    metrics/vendor: {receivers: [otlp], processors: [batch], exporters: [<your-exporter>]}
```

On the dashboard pipeline, preserve the agent's attributes, including `service.name`, `host.id`, and
`container.id`. There's no need to send that dashboard a metrics pipeline: it reads the samples instead.
Check that a container has live figures in Sounding and that a gauge such as `sounding.container.cpu.usage` appears
in your other tool, without `sounding.tick` in that tool's logs.

## Your tools only

Point the agent at a collector or an OTLP receiver in your observability stack. For a collector, use the
`logs/vendor` and `metrics/vendor` pipelines above without `logs/sounding`. A direct receiver gets the full
sample records as well as events and gauges; use a collector to drop the samples before they reach that receiver.
See [destination settings](../reference/configuration.md#destination) for headers, certificates, and gRPC.

## What the agent sends

For charts and alerts in your tools, use the `sounding.*` gauges. They carry the latest figures, such as the number
of CPU cores a container is using. The [metrics reference](../reference/metrics.md#reading-the-numbers) lists
the gauge names, units, and attributes. To see what happened around a change, look for `sounding.event` log records:
each carries the event message plus `sounding.kind` and `sounding.level`.

The dashboard uses `sounding.tick` log records instead. Each record carries a full JSON sample in its `sounding.tick`
attribute, so the dashboard can show details like process command lines and individual connections that gauges
don't carry.

All three carry `service.name=sounding-agent`, `service.version`, `service.instance.id`, `container.id`,
`container.name`, `host.id`, and `host.name` as resource attributes. The service instance ID is the container ID.
See [what can be sensitive](secure-sounding.md#send-soundings-data-to-other-tools) before forwarding data.

**When gauges start:** The agent doesn't send gauges to the Sounding dashboard. If metrics and capture requests
use the same HTTP base URL, the agent starts gauges only after the capture check shows that address isn't a dashboard.
An unreachable endpoint or an unrecognized server error leaves the check unresolved. Metrics sent over gRPC or to a
separate base URL don't wait for that check. The agent sends gauges after it successfully sends the samples.

### Keep only the metrics you need

Busy containers can send many series for processes, threads, and peers. To drop these before exporting, add a
filter to the vendor metrics pipeline before `batch`:

```yaml title="Collector configuration (fragment)"
processors:
  filter/fewer-metrics:
    metrics:
      metric:
        - 'IsMatch(name, "^sounding[.](process|thread|peer)[.]")'
service:
  pipelines:
    metrics/vendor: {receivers: [otlp], processors: [filter/fewer-metrics, batch], exporters: [<your-exporter>]}
```
