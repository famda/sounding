namespace Sounding.Shared;

// A packet capture the dashboard hands an agent: what the agent's long poll for captures returns.
public sealed record CaptureOrder(long Id, int Seconds)
{
    // On every answer the dashboard gives the poll, so an agent can tell the dashboard from anything else at its address.
    public const string DashboardHeader = "Sounding-Dashboard";
}
