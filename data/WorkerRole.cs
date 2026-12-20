namespace Eisenberg.Data;

/// <summary>
/// Which background work one worker process hosts. Compose runs one process per role, so a long
/// interpretation no longer shares a process with document reading or record builds. Empty means
/// every role, for a single-worker deployment.
/// </summary>
public static class WorkerRole
{
    public const string All = "all";
    public const string Documents = "documents";
    public const string Interpretation = "interpretation";
    public const string Records = "records";
    public const string Process = "process";

    public static string Parse(string? value)
    {
        var role = (value ?? "").Trim().ToLowerInvariant();
        if (role.Length == 0 || role == All) return All;
        if (role is Documents or Interpretation or Records or Process) return role;
        throw new InvalidOperationException("WORKER_ROLE must be documents, interpretation, records, process, or all.");
    }

    public static bool Runs(string role, string needed) => role == All || role == needed;
}
