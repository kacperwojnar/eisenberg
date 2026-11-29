using System.Text.Json;

namespace Eisenberg.Data;

/// <summary>
/// A message that must reach RabbitMQ. It is written in the same database transaction as the change
/// that caused it, so a committed change can never lose its message. A dispatcher sends rows whose
/// <see cref="SentAt"/> is still empty and retries until the broker confirms them.
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public string Queue { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

public static class RebuildStatus
{
    public const string Done = "done";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

/// <summary>
/// The worker's record of one rebuild request. Its key is the request id, so a request that is
/// delivered twice is rebuilt once.
/// </summary>
public sealed class RecordRebuild
{
    public Guid RequestId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid FormId { get; set; }
    public Guid ModelId { get; set; }
    public string Status { get; set; } = RebuildStatus.Failed;
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid Version { get; set; }
}

/// <summary>Rebuild the records of one organization against one published model.</summary>
public sealed record RecordsRebuildRequest(Guid RequestId, Guid OrganizationId, Guid FormId, Guid ModelId);

public static class Outbox
{
    public const string RecordsRebuildQueue = "organization-records-rebuild-requested";

    /// <summary>A failed rebuild is tried this many times in all before it stays failed.</summary>
    public const int MaxRebuildAttempts = 5;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<OutboxMessage> RecordsRebuilds(Guid formId, Guid modelId, IEnumerable<Guid> organizationIds, DateTimeOffset now) =>
        organizationIds.Distinct()
            .Select(organizationId => RecordsRebuild(new RecordsRebuildRequest(Guid.NewGuid(), organizationId, formId, modelId), now))
            .ToList();

    public static OutboxMessage RecordsRebuild(RecordsRebuildRequest request, DateTimeOffset now, DateTimeOffset? notBefore = null) => new()
    {
        Id = Guid.NewGuid(),
        Queue = RecordsRebuildQueue,
        PayloadJson = JsonSerializer.Serialize(request, Options),
        CreatedAt = now,
        NextAttemptAt = notBefore ?? now
    };

    public static RecordsRebuildRequest ParseRecordsRebuild(string json) =>
        JsonSerializer.Deserialize<RecordsRebuildRequest>(json, Options) is { RequestId: var id } request && id != Guid.Empty
            ? request
            : throw new FormatException("The rebuild request has no request id.");

    /// <summary>Waits 2, 4, 8 … seconds between sends, never more than five minutes.</summary>
    public static TimeSpan SendDelay(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, Math.Clamp(attempts, 1, 16))));

    /// <summary>Waits 1, 2, 4, 8 minutes between rebuild attempts.</summary>
    public static TimeSpan RebuildRetryDelay(int attempts) =>
        TimeSpan.FromMinutes(Math.Pow(2, Math.Clamp(attempts - 1, 0, 10)));

    /// <summary>
    /// A request is stale when the form has since published another model, or the organization no
    /// longer receives the form. The newer publication carries its own request.
    /// </summary>
    public static bool IsStale(RecordsRebuildRequest request, Guid? currentPublishedModelId, bool organizationReceivesForm) =>
        currentPublishedModelId != request.ModelId || !organizationReceivesForm;

    /// <summary>True when an earlier delivery of the same request already finished.</summary>
    public static bool AlreadyFinished(RecordRebuild? earlier) =>
        earlier is { Status: RebuildStatus.Done or RebuildStatus.Skipped };
}
