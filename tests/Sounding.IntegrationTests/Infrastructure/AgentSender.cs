using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sounding.Agent;
using Sounding.Agent.Identity;
using Sounding.Agent.Reporting;
using Sounding.Agent.Sampling;

namespace Sounding.IntegrationTests.Infrastructure;

// An agent's sending side, as the agent builds it (the OpenTelemetry SDK and its OTLP exporter): its ticks go through
// the same buffer and requests as a running agent's.
public sealed class AgentSender : IDisposable
{
    private readonly IHost _host;

    private AgentSender(TickAgent agent, Func<string, string?> environment)
    {
        Agent = agent;
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddSingleton(new HostIdentity(agent.HostId, agent.HostName, agent.HostNameSet, agent.ContainerId, agent.Name));
        Destination = OtlpDestination.Resolve(environment);
        OtlpReporter.AddTo(builder, Destination);
        _host = builder.Build();
        Reporter = _host.Services.GetRequiredService<OtlpReporter>();
        Sender = new TickSender(new TickBuffer(1000, 64 * Samples.MiB), Reporter, NullLogger.Instance);
    }

    public TickAgent Agent { get; }
    public OtlpDestination Destination { get; }
    public IServiceProvider Services => _host.Services;
    public OtlpReporter Reporter { get; }
    public TickSender Sender { get; }
    public TickBuffer Buffer => Sender.Buffer;

    // To the dashboard's OTLP port, with SOUNDING_OTLP_* (and any more of them given).
    public static AgentSender To(Uri endpoint, TickAgent? agent = null, params (string Name, string Value)[] more) =>
        new(agent ?? TestAgent.NewIdentity(), name => name == "SOUNDING_OTLP_ENDPOINT"
            ? endpoint.ToString()
            : more.FirstOrDefault(v => v.Name == name).Value);

    // With these variables only, as the container's environment.
    public static AgentSender With(TickAgent? agent, params (string Name, string Value)[] environment) =>
        new(agent ?? TestAgent.NewIdentity(), name => environment.FirstOrDefault(v => v.Name == name).Value);

    // The ticks, as this agent, sent as an agent sends them: buffered, then a request per chunk.
    public Task<bool> SendAsync(params TickRecord[] ticks)
    {
        foreach (var tick in ticks)
        {
            Buffer.Add(new Tick(tick with { Agent = Agent }));
        }

        return Sender.SendAsync(TestContext.Current.CancellationToken);
    }

    // The agent's capture channel, polling its dashboard: the answers tell the agent whether its metrics go to one.
    public async Task<CapturePoll> PollCapturesAsync()
    {
        var poll = new CapturePoll(this);
        await poll.Channel.StartAsync(TestContext.Current.CancellationToken);
        return poll;
    }

    public void Dispose() => _host.Dispose();
}

public sealed class CapturePoll : IAsyncDisposable
{
    private readonly TrafficSampler _traffic;

    internal CapturePoll(AgentSender agent)
    {
        var a = agent.Agent;
        var identity = new HostIdentity(a.HostId, a.HostName, a.HostNameSet, a.ContainerId, a.Name);
        _traffic = new TrafficSampler(Options.Create(new AgentOptions()), identity, NullLogger<TrafficSampler>.Instance);
        Channel = new CaptureChannel(agent.Destination, _traffic, identity, agent.Reporter, NullLogger<CaptureChannel>.Instance);
    }

    public CaptureChannel Channel { get; }

    public async ValueTask DisposeAsync()
    {
        await Channel.StopAsync(CancellationToken.None);
        Channel.Dispose();
        _traffic.Dispose();
    }
}
