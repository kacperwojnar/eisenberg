using Eisenberg.Contracts;
using MassTransit;

namespace Eisenberg.Data.Messaging;

/// <summary>How long the process waits at each step before it gives up and unfreezes the form.</summary>
public sealed record ReinterpretationTimeouts(TimeSpan Interpretation, TimeSpan Review)
{
    public static ReinterpretationTimeouts Default { get; } = new(TimeSpan.FromHours(3), TimeSpan.FromDays(3));
}

/// <summary>
/// Form change → freeze → interpret → review → migrate → publish → unfreeze.
/// The API freezes fill and queues the run in the same save that starts the process, so the first
/// state is already Interpreting. Every step that touches records runs in a consumer; this machine
/// only decides what comes next and what to undo. Compensation is always the same: unfreeze, keep
/// the published model, and leave the form-change report open.
/// </summary>
public sealed class ReinterpretationStateMachine : MassTransitStateMachine<ReinterpretationState>
{
    public State Interpreting { get; private set; } = null!;
    public State AwaitingReview { get; private set; } = null!;
    public State Migrating { get; private set; } = null!;
    public State AwaitingMigrationReview { get; private set; } = null!;
    public State Publishing { get; private set; } = null!;
    public State Completed { get; private set; } = null!;
    public State Rejected { get; private set; } = null!;
    public State Failed { get; private set; } = null!;
    public State TimedOut { get; private set; } = null!;

    public Event<ReinterpretationStarted> Started { get; private set; } = null!;
    public Event<InterpretationFinished> InterpretationFinished { get; private set; } = null!;
    public Event<DraftAccepted> DraftAccepted { get; private set; } = null!;
    public Event<ReinterpretationRejected> RejectedByAdmin { get; private set; } = null!;
    public Event<MigrationProposed> MigrationProposed { get; private set; } = null!;
    public Event<Fault<ProposeMigration>> MigrationFaulted { get; private set; } = null!;
    public Event<MigrationAccepted> MigrationAccepted { get; private set; } = null!;
    public Event<ReinterpretationPublished> Published { get; private set; } = null!;
    public Event<Fault<ApplyReinterpretation>> PublishFaulted { get; private set; } = null!;

    public Schedule<ReinterpretationState, InterpretationTimedOut> InterpretationTimeout { get; private set; } = null!;
    public Schedule<ReinterpretationState, ReviewTimedOut> ReviewTimeout { get; private set; } = null!;

    /// <summary>States in which the process is still running and fill is still frozen.</summary>
    public static readonly string[] ActiveStates = [nameof(Interpreting), nameof(AwaitingReview), nameof(Migrating), nameof(AwaitingMigrationReview), nameof(Publishing)];

    public ReinterpretationStateMachine() : this(ReinterpretationTimeouts.Default)
    {
    }

    public ReinterpretationStateMachine(ReinterpretationTimeouts timeouts)
    {
        InstanceState(x => x.CurrentState);

        Event(() => Started, e => e.CorrelateById(m => m.Message.ProcessId));
        Event(() => InterpretationFinished, e =>
        {
            e.CorrelateBy((saga, context) => saga.RunId == context.Message.RunId);
            // A run that stops at once (for example, the address does not open) can finish before this process has stored its
            // start, because the two messages travel on different queues. When the run belongs to a
            // process, fail the delivery so the endpoint's retry tries again once the process is stored.
            // (Redeliver would not help: the redelivered copy keeps its message id, and the inbox drops it.)
            // A plain run has no process, and its event is dropped.
            e.OnMissingInstance(m => m.ExecuteAsync(context => context.Message.ProcessId is not null
                ? throw new InvalidOperationException($"Process {context.Message.ProcessId} for run {context.Message.RunId} is not stored yet.")
                : Task.CompletedTask));
        });
        Event(() => DraftAccepted, e => { e.CorrelateById(m => m.Message.ProcessId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => RejectedByAdmin, e => { e.CorrelateById(m => m.Message.ProcessId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => MigrationProposed, e => { e.CorrelateById(m => m.Message.ProcessId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => MigrationFaulted, e => { e.CorrelateById(m => m.Message.Message.ProcessId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => MigrationAccepted, e => { e.CorrelateById(m => m.Message.ProcessId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => Published, e => { e.CorrelateById(m => m.Message.ProcessId); e.OnMissingInstance(m => m.Discard()); });
        Event(() => PublishFaulted, e => { e.CorrelateById(m => m.Message.Message.ProcessId); e.OnMissingInstance(m => m.Discard()); });

        Schedule(() => InterpretationTimeout, x => x.InterpretationTimeoutTokenId, s =>
        {
            s.Delay = timeouts.Interpretation;
            s.Received = r => { r.CorrelateById(m => m.Message.ProcessId); r.OnMissingInstance(m => m.Discard()); };
        });
        Schedule(() => ReviewTimeout, x => x.ReviewTimeoutTokenId, s =>
        {
            s.Delay = timeouts.Review;
            s.Received = r => { r.CorrelateById(m => m.Message.ProcessId); r.OnMissingInstance(m => m.Discard()); };
        });

        // A late or repeated event in a state that does not expect it changes nothing.
        OnUnhandledEvent(context => context.Ignore());

        Initially(
            When(Started)
                .Then(context =>
                {
                    var saga = context.Saga;
                    var message = context.Message;
                    saga.FormId = message.FormId;
                    saga.ReportId = message.ReportId;
                    saga.RunId = message.RunId;
                    saga.PreviousModelId = message.PreviousModelId;
                    saga.FreezeMode = FreezeMode.Normalize(message.FreezeMode);
                    saga.CreatedAt = DateTimeOffset.UtcNow;
                    saga.UpdatedAt = saga.CreatedAt;
                })
                .Schedule(InterpretationTimeout, context => new InterpretationTimedOut(context.Saga.CorrelationId))
                .TransitionTo(Interpreting));

        During(Interpreting,
            When(InterpretationFinished, context => context.Message.Succeeded && context.Message.DraftModelId is not null)
                .Then(context =>
                {
                    context.Saga.DraftModelId = context.Message.DraftModelId;
                    Touch(context.Saga);
                })
                .Unschedule(InterpretationTimeout)
                .Schedule(ReviewTimeout, context => new ReviewTimedOut(context.Saga.CorrelationId))
                .Publish(context => Notice(context.Saga, "review-ready", "A new draft is ready for review. Accept it to propose the record migration, or reject it to unfreeze the form."))
                .TransitionTo(AwaitingReview),
            When(InterpretationFinished, context => !context.Message.Succeeded || context.Message.DraftModelId is null)
                .Unschedule(InterpretationTimeout)
                .Then(context => Fail(context.Saga, "The interpretation did not finish: " + context.Message.StatusText))
                .Publish(context => Unfreeze(context.Saga, handled: false))
                .Publish(context => Notice(context.Saga, "process-failed", context.Saga.FailureReason!))
                .TransitionTo(Failed),
            When(InterpretationTimeout.Received)
                .Then(context => Fail(context.Saga, "The interpretation did not finish in time."))
                .Publish(context => Unfreeze(context.Saga, handled: false))
                .Publish(context => Notice(context.Saga, "process-timed-out", context.Saga.FailureReason!))
                .TransitionTo(TimedOut));

        During(AwaitingReview,
            When(DraftAccepted)
                .Unschedule(ReviewTimeout)
                .Then(context => Touch(context.Saga))
                .Publish(context => new ProposeMigration(context.Saga.CorrelationId, context.Saga.FormId, context.Saga.PreviousModelId, context.Saga.DraftModelId!.Value))
                .TransitionTo(Migrating));

        During(Migrating,
            When(MigrationProposed)
                .Then(context => Touch(context.Saga))
                .Schedule(ReviewTimeout, context => new ReviewTimedOut(context.Saga.CorrelationId))
                .Publish(context => Notice(context.Saga, "migration-ready", $"The record migration for {context.Message.OrganizationCount} organization(s) is ready for review."))
                .TransitionTo(AwaitingMigrationReview),
            When(MigrationFaulted)
                .Then(context => Fail(context.Saga, "The record migration could not be proposed: " + FirstError(context.Message)))
                .Publish(context => Unfreeze(context.Saga, handled: false))
                .Publish(context => Notice(context.Saga, "process-failed", context.Saga.FailureReason!))
                .TransitionTo(Failed));

        During(AwaitingMigrationReview,
            When(MigrationAccepted)
                .Unschedule(ReviewTimeout)
                .Then(context =>
                {
                    context.Saga.SkipOrganizationIdsJson = System.Text.Json.JsonSerializer.Serialize(context.Message.SkipOrganizationIds ?? []);
                    Touch(context.Saga);
                })
                .Publish(context => new ApplyReinterpretation(context.Saga.CorrelationId, context.Saga.FormId, context.Saga.DraftModelId!.Value, context.Message.SkipOrganizationIds ?? []))
                .TransitionTo(Publishing));

        During(AwaitingReview, AwaitingMigrationReview,
            When(ReviewTimeout.Received)
                .Then(context => Fail(context.Saga, "Nobody reviewed the process in time."))
                .Publish(context => Unfreeze(context.Saga, handled: false))
                .Publish(context => Notice(context.Saga, "process-timed-out", context.Saga.FailureReason!))
                .TransitionTo(TimedOut));

        // Publishing is one transaction in its consumer, so it cannot be stopped halfway; reject is refused there.
        During(Interpreting, AwaitingReview, Migrating, AwaitingMigrationReview,
            When(RejectedByAdmin)
                .Unschedule(InterpretationTimeout)
                .Unschedule(ReviewTimeout)
                .Then(context => Fail(context.Saga, "Rejected: " + context.Message.Reason))
                .Publish(context => Unfreeze(context.Saga, handled: false))
                .TransitionTo(Rejected));

        During(Publishing,
            When(Published)
                .Then(context => Touch(context.Saga))
                .Publish(context => Unfreeze(context.Saga, handled: true))
                .Publish(context => Notice(context.Saga, "process-completed", "The new model is published and the form is unfrozen."))
                .TransitionTo(Completed),
            When(PublishFaulted)
                .Then(context => Fail(context.Saga, "Publishing failed and nothing was changed: " + FirstError(context.Message)))
                .Publish(context => Unfreeze(context.Saga, handled: false))
                .Publish(context => Notice(context.Saga, "process-failed", context.Saga.FailureReason!))
                .TransitionTo(Failed));
    }

    private static void Touch(ReinterpretationState saga) => saga.UpdatedAt = DateTimeOffset.UtcNow;

    private static void Fail(ReinterpretationState saga, string reason)
    {
        saga.FailureReason = reason.Length > 500 ? reason[..500] : reason;
        Touch(saga);
    }

    private static UnfreezeFormFill Unfreeze(ReinterpretationState saga, bool handled) =>
        new(saga.CorrelationId, saga.FormId, handled ? saga.ReportId : null, saga.FailureReason ?? "completed");

    private static AdminNotice Notice(ReinterpretationState saga, string kind, string text) =>
        new(NewId.NextGuid(), kind, text, saga.FormId, saga.RunId, saga.CorrelationId);

    private static string FirstError<T>(Fault<T> fault) =>
        fault.Exceptions?.FirstOrDefault()?.Message ?? "unknown error";
}
