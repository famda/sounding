---
title: Set up Sounding with Aspire
description: Get one container reporting from your Aspire AppHost, then add monitoring to the rest of your deployment.
---

Start with one Redis container. You'll see it in the Sounding dashboard, where you can watch its CPU and memory
as it runs. Once that works, you can add the agent to your own container resources without setting up a separate
dashboard for each one.

![WithSounding adds the agent to monitored containers. The agents send their figures over OTLP to the Sounding dashboard, which stores them in a PostgreSQL resource and shows each container live.](../../assets/aspire.svg)

You need an AppHost on **Aspire 17 or later**, **.NET 10 or later**, and Docker running x86-64 or ARM64 Linux
containers. If you want to explore an existing AppHost instead, see the
[Sounding Aspire samples](https://github.com/famda/sounding-aspire/tree/main/src/samples).

## 1. Add the package

From your AppHost project folder, add the Sounding package:

```sh
dotnet add package Sounding.Aspire.Hosting
```

In a single-file AppHost, use this directive at the top of `apphost.cs` instead:

```csharp title="apphost.cs"
#:package Sounding.Aspire.Hosting@2.0.0
```

The database example also uses the `Aspire.Hosting.PostgreSQL` package. Add it to the AppHost if you don't already
use that integration.

## 2. Add Sounding to your AppHost

Add these resources to your AppHost. If you're adding them to an existing application, use your existing `builder`
and put the resource declarations before `builder.Build().Run()`.

```csharp title="AppHost.cs"
var builder = DistributedApplication.CreateBuilder(args);

var database = builder.AddPostgres("postgres")
    .WithDataVolume()
    .AddDatabase("sounding-db");

var sounding = builder.AddSoundingDashboard("sounding", database);

builder.AddContainer("cache", "redis", "8.2")
    .WithSounding(sounding);

builder.Build().Run();
```

`WithSounding` adds the agent to the Redis image and points it at the Sounding dashboard. Redis still runs its
original command. Only the dashboard connects to PostgreSQL, where it keeps the history.

## 3. Run the AppHost and open Sounding

```sh
aspire run
```

In the Aspire dashboard, wait for **sounding** to become **Healthy**, then open its URL. In Sounding, select your
host and open **cache**. On Docker Desktop, the host is Docker's Linux virtual machine, not your Windows or macOS
machine.

### Make your first check

Open **Memory**, choose **1m**, and watch a few samples arrive. The line can stay nearly flat while Redis is idle;
what matters at this point is that the header says **Live** and new samples keep appearing. If there's traffic to
one of your own monitored containers, you can use the same view to see whether its memory changes as it works.

If **cache** doesn't appear, see [My container doesn't appear](../troubleshooting/troubleshoot.md#my-container-doesnt-appear).

## Monitor another container

Call `WithSounding(sounding)` on another container resource, including resources from integrations such as
`AddRedis` or `AddPostgres`. If you override an image's entrypoint with `WithEntrypoint`, call it before
`WithSounding` so the launcher uses your command. An `AddProject` resource runs as a process, not a container;
to monitor that application, use a `Dockerfile` and an `AddDockerfile` resource instead.

### Images you build

`WithSounding` doesn't modify images built from your own `Dockerfile`. Add the agent to the image and run the
existing command through the launcher, then use `WithSounding` on the `AddDockerfile` resource for the connection
to the dashboard.

```dockerfile title="Dockerfile (final stage excerpt)"
COPY --from=famda/sounding:agent-latest /opt/sounding /opt/sounding
ENTRYPOINT ["/opt/sounding/run", "dotnet", "MyApp.dll"]
```

See [how to preserve the original entrypoint and arguments](docker-compose.md#1-add-the-agent-to-your-image).

### Try a GPU workload

If your machine has an NVIDIA GPU and the [required driver and container support](../dashboard/monitor-gpus.md),
you can add an Ollama resource using `CommunityToolkit.Aspire.Hosting.Ollama`. Add this before `builder.Build().Run()`:

```csharp title="AppHost.cs (excerpt)"
builder.AddOllama("ollama")
    .WithGPUSupport(OllamaGpuVendor.Nvidia)
    .WithSounding(sounding);
```

The host's **GPU** page shows the card. Run a model and open the **ollama** container's **GPU** page to see how
much of the card it uses.

## Control host access

By default, `WithSounding` mounts the host's `/proc` read-only so the agent can see host network activity. Pass
`hostAccess: false` to omit the mount; the container still reports its own figures.

```csharp title="AppHost.cs (excerpt)"
builder.AddContainer("worker", "my-registry/worker", "1.4")
    .WithSounding(sounding, hostAccess: false);
```

Use `processDetails: true` only if you need details about processes running as other users. It grants the
container `SYS_PTRACE`. See [what needs extra access](../get-started/getting-started.md#optional-access).

## Sounding's data and the Aspire dashboard

By default, `WithSounding` points the Sounding agent at the Sounding dashboard, not Aspire's telemetry destination.
This keeps the two streams separate. If you want Sounding's metrics alongside your application's telemetry, put
a collector in between. Follow [the shared collector setup](../operate/opentelemetry-tools.md#the-dashboard-and-your-tools);
in Aspire, pass the dashboard endpoint to the collector and override the agent's destination after `WithSounding`.

Replace the `cache` declaration from step 2 with this excerpt, before `builder.Build().Run()`:

```csharp title="AppHost.cs (excerpt)"
var collector = builder.AddContainer("collector", "otel/opentelemetry-collector-contrib", "0.140.0")
    .WithBindMount("collector.yaml", "/etc/otelcol-contrib/config.yaml", isReadOnly: true)
    .WithHttpEndpoint(targetPort: 4318, name: "otlp")
    .WithEnvironment("SOUNDING_DASHBOARD", sounding.Resource.OtlpEndpoint);

builder.AddContainer("cache", "redis", "8.2")
    .WithSounding(sounding)
    .WithEnvironment("SOUNDING_OTLP_ENDPOINT", collector.GetEndpoint("otlp"));
```

In `collector.yaml`, use `${env:SOUNDING_DASHBOARD}` for the Sounding exporter. Send the other destination
gauges and events, not full samples, as in the shared guide. `WithSounding` still sets `SOUNDING_DASHBOARD_URL`
so the agent talks directly to Sounding for packet captures.

## Deploy

Run the AppHost locally first. To keep Sounding in a deployment, add the environment for your target:

### Docker Compose

Run `aspire add docker`, then add `builder.AddDockerComposeEnvironment("env");` to your AppHost before it builds.
The agents keep their read-only host mounts unless you disabled host access.

### Kubernetes

Run `aspire add kubernetes`, then add `builder.AddKubernetesEnvironment("k8s");` to your AppHost before it builds.
Aspire uses Helm and pushes the images it builds, so you need Helm and a registry your cluster can pull from.
Sounding reads each pod's node and identity and uses `namespace/workload` names.

Host access uses a host path. In namespaces enforcing the baseline or restricted
[Pod Security Standards](kubernetes.md#pod-security-standards), pass `hostAccess: false`.

### Azure Container Apps

The containers keep their agents, but the platform doesn't expose the host. You can see container figures,
not the host's network.

### Deploy and remove

The dashboard has no sign-in. If the deployment needs remote access, put the web endpoint behind authentication
and keep OTLP private. Expose only `http` with `.WithEndpoint("http", endpoint => endpoint.IsExternal = true)`,
not `WithExternalHttpEndpoints()`, which would expose `otlp` too. See [secure Sounding](../operate/secure-sounding.md).

Use `aspire publish` to inspect the generated files without deploying. Run `aspire deploy` to build the images
and deploy them; the machine you deploy from needs Docker. To remove the deployment, use `aspire destroy` after
checking that you've selected the environment you intend to remove.

## Next steps

Once your containers report, [find your way around the dashboard](../dashboard/find-your-way-around.md) or
[connect an AI assistant](../ai-assistants/connect-an-ai-assistant.md). The dashboard resource's `McpUrlExpression`
holds the MCP address. For package details, see [NuGet](https://www.nuget.org/packages/Sounding.Aspire.Hosting) or
the [package source](https://github.com/famda/sounding-aspire).
