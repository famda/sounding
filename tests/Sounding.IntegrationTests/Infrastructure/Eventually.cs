namespace Sounding.IntegrationTests.Infrastructure;

// Waits for what the dashboard does in the background (its fleet view follows the database within a second or two),
// polling with a deadline rather than sleeping.
public static class Eventually
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(100);

    // What reaches the dashboard through another hop, such as a collector, arrives a moment later.
    public static async Task<T> ValueAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        var until = DateTime.UtcNow + Deadline;
        while (true)
        {
            var value = await read();
            if (done(value) || DateTime.UtcNow > until) return value;
            await Task.Delay(Every, TestContext.Current.CancellationToken);
        }
    }

    public static async Task<HttpResponseMessage> ResponseAsync(Func<Task<HttpResponseMessage>> send, Func<HttpResponseMessage, bool> done)
    {
        var until = DateTime.UtcNow + Deadline;
        while (true)
        {
            var response = await send();
            if (done(response) || DateTime.UtcNow > until) return response;
            response.Dispose();
            await Task.Delay(Every, TestContext.Current.CancellationToken);
        }
    }
}
