namespace Eisenberg.Contracts;

// Typed contracts shared by api and worker. MassTransit names the exchanges after these types,
// so renaming or moving one is a breaking change for messages already in RabbitMQ.

// ---- Documents ----

/// <summary>A file was stored, or its reading switch changed. The worker reads it and rebuilds records. Attempt counts read retries.</summary>
public sealed record FileUploaded(Guid FileId, int Attempt = 1);

/// <summary>A user deleted a file. The worker removes its fragments from the index and rebuilds the organization's records.</summary>
public sealed record FileDeleted(Guid FileId, Guid OrganizationId);

// ---- Forms ----

/// <summary>An admin archived a form. The worker stops its queued runs so nothing new is interpreted for it.</summary>
public sealed record FormArchived(Guid FormId, DateTimeOffset ArchivedAt);

// ---- Interpretation ----

public sealed record InterpretationRequested(Guid RunId);

/// <summary>The run paused for the admin to sign in through the live view.</summary>
public sealed record InterpretationWaitingForSignIn(Guid RunId, Guid FormId, DateTimeOffset WaitingSince, DateTimeOffset Deadline);

/// <summary>Scheduled when a run starts waiting for sign-in. Ignored when the run has moved on.</summary>
public sealed record SignInDeadlinePassed(Guid RunId, DateTimeOffset WaitingSince);

/// <summary>
/// A run ended, whatever the outcome. DraftModelId is set when a draft model was saved. ProcessId names the
/// reinterpretation process that held the form when the run ended, or is null for a plain run.
/// </summary>
public sealed record InterpretationFinished(Guid RunId, Guid FormId, bool Succeeded, Guid? DraftModelId, string StatusText, Guid? ProcessId = null);

// ---- Records ----

/// <summary>Rebuild one organization's records against one published model. RequestId is the idempotency key.</summary>
public sealed record OrganizationRecordsRebuildRequested(Guid RequestId, Guid OrganizationId, Guid FormId, Guid ModelId);

/// <summary>One fact, several listeners: the records page, the extension's change feed, and the audit log.</summary>
public sealed record OrganizationRecordsRebuilt(Guid RequestId, Guid OrganizationId, Guid FormId, Guid ModelId, string Status, int RecordCount);

// ---- Form reinterpretation process (saga) ----

/// <summary>The admin started a reinterpretation from a form-change report. Fill is already frozen.</summary>
public sealed record ReinterpretationStarted(Guid ProcessId, Guid FormId, Guid ReportId, Guid RunId, Guid? PreviousModelId, string FreezeMode);

public sealed record DraftAccepted(Guid ProcessId);

/// <summary>The admin rejected the draft or the migration, or stopped the process. Fill unfreezes; the report stays open.</summary>
public sealed record ReinterpretationRejected(Guid ProcessId, string Reason);

/// <summary>Work out how each organization's records map from the published model to the draft. Changes no records.</summary>
public sealed record ProposeMigration(Guid ProcessId, Guid FormId, Guid? FromModelId, Guid ToModelId);

public sealed record MigrationProposed(Guid ProcessId, int OrganizationCount);

/// <summary>The admin accepted the migration. Organizations listed in SkipOrganizationIds are rebuilt from documents instead.</summary>
public sealed record MigrationAccepted(Guid ProcessId, Guid[] SkipOrganizationIds);

/// <summary>Publish the draft and apply the accepted migrations in one transaction.</summary>
public sealed record ApplyReinterpretation(Guid ProcessId, Guid FormId, Guid ModelId, Guid[] SkipOrganizationIds);

public sealed record ReinterpretationPublished(Guid ProcessId, Guid FormId, Guid ModelId);

/// <summary>Compensation and completion both end here: let users fill the form again.</summary>
public sealed record UnfreezeFormFill(Guid ProcessId, Guid FormId, Guid? HandledReportId, string Reason);

// Timeouts scheduled by the saga.
public sealed record InterpretationTimedOut(Guid ProcessId);

public sealed record ReviewTimedOut(Guid ProcessId);

// ---- Notifications ----

/// <summary>A message for the admin overview. Several producers, one consumer that stores it.</summary>
public sealed record AdminNotice(Guid Id, string Kind, string Text, Guid? FormId, Guid? RunId, Guid? ProcessId);
