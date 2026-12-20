using System.Diagnostics;

namespace Eisenberg.Data;

/// <summary>The correlation id and W3C trace parent of the request or message being handled.</summary>
public static class TraceScope
{
    private static readonly AsyncLocal<string?> Correlation = new();
    private static readonly AsyncLocal<string?> Parent = new();

    public static string? CorrelationId
    {
        get => Correlation.Value;
        set => Correlation.Value = value;
    }

    public static string? TraceParent
    {
        get => Parent.Value ?? Activity.Current?.Id;
        set => Parent.Value = value;
    }

    public static Activity? Continue(string name, string? traceParent)
    {
        if (string.IsNullOrWhiteSpace(traceParent)) return Activity.Current;
        var activity = new Activity(name);
        activity.SetParentId(traceParent);
        return activity.Start();
    }
}
