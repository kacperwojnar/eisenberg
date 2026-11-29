using Eisenberg.Contracts;

namespace Eisenberg.Data;

public static class RebuildStatus
{
    public const string Done = "done";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

/// <summary>
/// The worker's record of one rebuild request. Its key is the request id, so a request that is
/// delivered twice, even under different message ids, is rebuilt once.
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

public static class Rebuilds
{
    public static IReadOnlyList<OrganizationRecordsRebuildRequested> Requests(Guid formId, Guid modelId, IEnumerable<Guid> organizationIds) =>
        organizationIds.Distinct()
            .Select(organizationId => new OrganizationRecordsRebuildRequested(Guid.NewGuid(), organizationId, formId, modelId))
            .ToList();

    /// <summary>
    /// A request is stale when the form has since published another model, or the organization no
    /// longer receives the form. The newer publication carries its own request.
    /// </summary>
    public static bool IsStale(OrganizationRecordsRebuildRequested request, Guid? currentPublishedModelId, bool organizationReceivesForm) =>
        currentPublishedModelId != request.ModelId || !organizationReceivesForm;

    /// <summary>True when an earlier delivery of the same request already finished.</summary>
    public static bool AlreadyFinished(RecordRebuild? earlier) =>
        earlier is { Status: RebuildStatus.Done or RebuildStatus.Skipped };
}
