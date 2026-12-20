using System.Collections.Concurrent;

/// <summary>A small in-process limit for the model calls the extension can make.</summary>
static class RequestLimits
{
    private static readonly ConcurrentDictionary<string, Window> Windows = new();

    public static bool Allow(string key, int limit, TimeSpan window)
    {
        var now = DateTimeOffset.UtcNow;
        var current = Windows.AddOrUpdate(key,
            _ => new Window(now, 1),
            (_, existing) => now - existing.Started >= window ? new Window(now, 1) : existing with { Count = existing.Count + 1 });
        return current.Count <= limit;
    }

    private sealed record Window(DateTimeOffset Started, int Count);
}
