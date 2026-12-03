---
title: What Sounding provides
description: Follow a restart investigation and see how an assistant uses Sounding's tools, prompts, and resources.
---

Your worker keeps restarting. By the time you look, it's running again. An assistant connected to Sounding can
look at what happened before the restart instead of guessing from the container's current state. You don't need
to know a tool name to get started.

## From question to evidence

Ask, "Why does `worker` keep restarting? Show me the evidence and tell me what you can't confirm."

The assistant can start with `diagnose` to find the restarts and the last reported exit reason. If the results
point to memory, `get_process_trends` shows whether one process was using more memory over time. That can narrow
your search to a process, but growth on its own doesn't show what killed it.

The assistant can then use `check` to ask whether the worker was killed for running out of memory. Look for an
answer that ties the conclusion to measurements and times. If the data only suggests a cause, the answer should
say so. For a complete investigation you can run yourself, [try the memory leak tutorial](tutorial-find-a-memory-leak.md).

## What your assistant receives

The [MCP](https://modelcontextprotocol.io) connection gives your assistant read-only tools for looking up monitoring
data. Sounding also sends investigation guidance. Some assistants let you pick a ready-made prompt or attach a
resource; if yours doesn't, you can still ask the same questions in your own words.

## Tools

Use the tool names below when you want to understand which lookup an assistant ran. In ordinary use, describe
the problem and the time it happened rather than giving the assistant a list of tools to call.

| To answer | Look for |
|---|---|
| What's wrong right now, and what should we check next? | `diagnose` |
| Where does a failing request lead? | `trace_failure` |
| What changed, even if the problem is already over? | `what_changed`, `get_timeline`, `get_events` |
| Is a specific explanation supported by the evidence? | `check` |
| How did one period differ from another? | `compare_periods` |
| Are containers competing for host resources? | `get_host_contention` |
| Which services call one another, and are those calls failing? | `get_dependencies` |

Once the assistant knows where to look, it can read the details:

| To see | Look for |
|---|---|
| The machines and their latest figures | `list_hosts`, `get_host` |
| The containers and their current state | `list_containers`, `get_container` |
| Host or container figures over time | `get_metrics` |
| Busy processes, memory growth, or what ran at a given time | `get_process_trends`, `get_processes` |
| Open ports, peers, and connections with problems | `get_network`, `get_connections` |
| Recent application output | `get_logs` |
| What fills a container's disk, and when it may be full | `get_storage` |

When a tool needs a host or container, use the name you see in the dashboard. If more than one matches, tell
the assistant which one you mean.

## Instructions

When the assistant connects, Sounding gives it guidance on how to investigate. Start with the symptom, follow
the evidence, and stop once there's enough to answer. A useful answer names the affected service, quotes figures
and UTC times, and says what the data couldn't confirm.

**Healthy** describes now, not what happened earlier. `diagnose` uses recent events for context; for an incident
that's already over, ask what changed during that period. **Not reporting** alone doesn't mean a container is
down. Callers failing to get a response are separate evidence. Likewise, a brief CPU burst or full GPU memory
isn't by itself evidence that a workload slowed or failed.

## Prompts

If your assistant displays MCP prompts, you can start an investigation by choosing one:

| Prompt | When to use it | What you supply |
|---|---|---|
| `investigate` | Something is failing or slow | The problem, and optionally the container and when it started |
| `check_health` | You want a check across the fleet | Nothing |
| `review_container` | You want to check one container's health, limits, and dependencies | The container |

Sounding can suggest host and container names while you fill in a prompt, if your assistant supports suggestions.

## Resources

Resources give your assistant something to refer to while it answers. The **Metrics reference** and
**Events reference** explain the figures and event names. The **Host** and **Container** resources give
the latest figures for one machine or container. Tools are still what the assistant uses to make a fresh lookup.

## Explore it in the MCP Inspector

This exercise is optional. If you want to see exactly what a tool returns, the
[MCP Inspector](https://github.com/modelcontextprotocol/inspector) lets you run it directly, without a model.
Add this fragment to the `compose.yaml` that runs the dashboard. The example uses Compose's inline config
support and assumes the dashboard service is named `dashboard`. The Inspector's port is published on loopback only.

```yaml title="compose.yaml (fragment)"
services:
  mcp-inspector:
    image: ghcr.io/modelcontextprotocol/inspector:2.15.0
    ports: ["127.0.0.1:6274:6274"]
    environment:
      DANGEROUSLY_BIND_ALL_INTERFACES: "true"
      MCP_INSPECTOR_SECRET_STORE: memory
      MCP_CATALOG_PATH: /catalog/mcp.json
    configs:
      - source: mcp-catalog
        target: /catalog/mcp.json

configs:
  mcp-catalog:
    content: |
      {"mcpServers": {"sounding": {"type": "streamable-http", "url": "http://dashboard:8080/mcp"}}}
```

With the dashboard running, start the Inspector:

```sh
docker compose up -d mcp-inspector
```

Open [http://localhost:6274](http://localhost:6274), switch **sounding** on, then choose **Tools → diagnose →
Execute Tool**. Look for the affected container and the suggested next lookup.

![The MCP Inspector running Sounding's diagnose tool](../../assets/mcp-inspector-tools.png)

Open **Prompts → investigate** to see how Sounding describes an investigation to the assistant:

![The MCP Inspector showing the investigate prompt](../../assets/mcp-inspector-prompt.png)

When you're done, `docker compose stop mcp-inspector` stops the Inspector without stopping Sounding.

## Next steps

[Connect your assistant](connect-an-ai-assistant.md) or [try the memory leak tutorial](tutorial-find-a-memory-leak.md)
to see which evidence holds up when a worker restarts.
