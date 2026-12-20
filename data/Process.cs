namespace Eisenberg.Data;

public static class FreezeMode
{
    /// <summary>The API refuses fill plans for the form, and the extension says why.</summary>
    public const string Block = "block";
    /// <summary>Filling still works with the old model, and the extension warns that the form changed.</summary>
    public const string Warn = "warn";

    public static string Normalize(string? value) => value == Warn ? Warn : Block;
}

/// <summary>
/// The durable state of one reinterpretation after a form-change report. MassTransit loads and saves
/// it; CorrelationId is the process id.
/// </summary>
public sealed class ReinterpretationState : MassTransit.SagaStateMachineInstance
{
    public Guid CorrelationId { get; set; }
    public string CurrentState { get; set; } = "";
    public Guid FormId { get; set; }
    public Guid ReportId { get; set; }
    public Guid RunId { get; set; }
    public Guid? PreviousModelId { get; set; }
    public Guid? DraftModelId { get; set; }
    public string FreezeMode { get; set; } = Data.FreezeMode.Block;
    public string SkipOrganizationIdsJson { get; set; } = "[]";
    public string? FailureReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? InterpretationTimeoutTokenId { get; set; }
    public Guid? ReviewTimeoutTokenId { get; set; }
}

public static class MigrationStatus
{
    public const string Proposed = "proposed";
    public const string Applied = "applied";
    public const string Skipped = "skipped";
    public const string Discarded = "discarded";
}

/// <summary>
/// One organization's proposed move from the published model to a draft. It keeps the records as they
/// were (Before) and as they would be (After), so nothing changes until the process publishes.
/// </summary>
public sealed class RecordMigration
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? FromModelId { get; set; }
    public Guid ToModelId { get; set; }
    public string Status { get; set; } = MigrationStatus.Proposed;
    public string BeforeJson { get; set; } = "[]";
    public string AfterJson { get; set; } = "[]";
    public string ProblemsJson { get; set; } = "[]";
    public int KeptCount { get; set; }
    public int DroppedCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
}

public sealed class AdminNoticeRow
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public Guid? FormId { get; set; }
    public Guid? RunId { get; set; }
    public Guid? ProcessId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>A change feed the records page and the extension poll to know when to refresh.</summary>
public sealed class RecordsChange
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid FormId { get; set; }
    public Guid ModelId { get; set; }
    public string Reason { get; set; } = "";
    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>One live notice written from a Kafka fact, for the notification stream.</summary>
public sealed class LiveNotice
{
    public long Id { get; set; }
    public Guid EventId { get; set; }
    public Guid? OrganizationId { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

/// <summary>How far a user got filling one record. The entered values are not stored.</summary>
public sealed class FillSession
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public Guid FormId { get; set; }
    public Guid InstanceId { get; set; }
    public int Step { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One counted use of a paid or limited step: a chat question, a screenshot lookup, a document read, or a record rebuild.</summary>
public sealed class UsageEvent
{
    public Guid Id { get; set; }
    public Guid? OrganizationId { get; set; }
    public Guid? UserId { get; set; }
    public string Kind { get; set; } = "";
    public int Units { get; set; } = 1;
    public DateTimeOffset At { get; set; }
}

public sealed class AuditEntry
{
    public Guid Id { get; set; }
    public DateTimeOffset At { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public Guid? OrganizationId { get; set; }
    public Guid? FormId { get; set; }
}
