using Eisenberg.Contracts;
using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Eisenberg.Tests;

public class ReinterpretationSagaTests
{
    private sealed class FailingApply : IConsumer<ApplyReinterpretation>
    {
        public Task Consume(ConsumeContext<ApplyReinterpretation> context) => throw new InvalidOperationException("database is gone");
    }

    private static async Task<(ServiceProvider Provider, ITestHarness Harness, ISagaStateMachineTestHarness<ReinterpretationStateMachine, ReinterpretationState> Saga)> StartAsync(
        TimeSpan? review = null, bool failPublish = false)
    {
        var provider = new ServiceCollection()
            .AddSingleton(new ReinterpretationTimeouts(TimeSpan.FromMinutes(30), review ?? TimeSpan.FromMinutes(30)))
            .AddMassTransitTestHarness(x =>
            {
                x.AddDelayedMessageScheduler();
                x.AddSagaStateMachine<ReinterpretationStateMachine, ReinterpretationState>();
                if (failPublish) x.AddConsumer<FailingApply>();
                x.UsingInMemory((context, cfg) =>
                {
                    cfg.UseDelayedMessageScheduler();
                    cfg.ConfigureEndpoints(context);
                });
            })
            .BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        harness.TestTimeout = TimeSpan.FromSeconds(10);
        await harness.Start();
        return (provider, harness, harness.GetSagaStateMachineHarness<ReinterpretationStateMachine, ReinterpretationState>());
    }

    private sealed record Ids(Guid Process, Guid Form, Guid Report, Guid Run, Guid Previous, Guid Draft);

    private static Ids NewIds() => new(NewId.NextGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    private static async Task ReachReviewAsync(ITestHarness harness, ISagaStateMachineTestHarness<ReinterpretationStateMachine, ReinterpretationState> saga, Ids ids)
    {
        await harness.Bus.Publish(new ReinterpretationStarted(ids.Process, ids.Form, ids.Report, ids.Run, ids.Previous, FreezeMode.Block));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.Interpreting));
        await harness.Bus.Publish(new InterpretationFinished(ids.Run, ids.Form, true, ids.Draft, "Finished."));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.AwaitingReview));
    }

    [Fact]
    public async Task The_happy_path_publishes_through_every_step_and_marks_the_report_handled()
    {
        var (provider, harness, saga) = await StartAsync();
        await using var _ = provider;
        var ids = NewIds();
        var skipped = Guid.NewGuid();

        await ReachReviewAsync(harness, saga, ids);
        Assert.True(await harness.Published.Any<AdminNotice>(m => m.Context.Message.ProcessId == ids.Process && m.Context.Message.Kind == "review-ready"));

        await harness.Bus.Publish(new DraftAccepted(ids.Process));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.Migrating));
        Assert.True(await harness.Published.Any<ProposeMigration>(m => m.Context.Message.ProcessId == ids.Process && m.Context.Message.FromModelId == ids.Previous && m.Context.Message.ToModelId == ids.Draft));

        await harness.Bus.Publish(new MigrationProposed(ids.Process, 2));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.AwaitingMigrationReview));

        await harness.Bus.Publish(new MigrationAccepted(ids.Process, [skipped]));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.Publishing));
        Assert.True(await harness.Published.Any<ApplyReinterpretation>(m => m.Context.Message.ProcessId == ids.Process && m.Context.Message.SkipOrganizationIds.Contains(skipped)));

        // Rejecting once publishing started is refused by the state machine: it stays in Publishing.
        await harness.Bus.Publish(new ReinterpretationRejected(ids.Process, "too late"));
        await harness.Bus.Publish(new ReinterpretationPublished(ids.Process, ids.Form, ids.Draft));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.Completed));
        Assert.True(await harness.Published.Any<UnfreezeFormFill>(m => m.Context.Message.ProcessId == ids.Process && m.Context.Message.HandledReportId == ids.Report));
    }

    [Fact]
    public async Task A_failed_interpretation_unfreezes_and_leaves_the_report_open()
    {
        var (provider, harness, saga) = await StartAsync();
        await using var _ = provider;
        var ids = NewIds();

        await harness.Bus.Publish(new ReinterpretationStarted(ids.Process, ids.Form, ids.Report, ids.Run, ids.Previous, FreezeMode.Block));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.Interpreting));
        await harness.Bus.Publish(new InterpretationFinished(ids.Run, ids.Form, false, null, "Failed: blocked."));

        Assert.NotNull(await saga.Exists(ids.Process, m => m.Failed));
        Assert.True(await harness.Published.Any<UnfreezeFormFill>(m => m.Context.Message.ProcessId == ids.Process && m.Context.Message.HandledReportId == null));
        Assert.False(await harness.Published.Any<ProposeMigration>());
    }

    [Fact]
    public async Task A_run_that_finishes_before_its_process_is_stored_still_fails_the_process()
    {
        // The worker can finish a run that stops at once before the saga has stored its start. With the
        // retry the worker endpoints use, the early event is tried again and finds the process.
        var provider = new ServiceCollection()
            .AddSingleton(new ReinterpretationTimeouts(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30)))
            .AddMassTransitTestHarness(x =>
            {
                x.AddDelayedMessageScheduler();
                x.AddConfigureEndpointsCallback((_, configurator) => configurator.UseMessageRetry(r => r.Intervals(200, 500, 1000, 2000)));
                x.AddSagaStateMachine<ReinterpretationStateMachine, ReinterpretationState>();
                x.UsingInMemory((context, cfg) =>
                {
                    cfg.UseDelayedMessageScheduler();
                    cfg.ConfigureEndpoints(context);
                });
            })
            .BuildServiceProvider(true);
        await using var _ = provider;
        var harness = provider.GetRequiredService<ITestHarness>();
        harness.TestTimeout = TimeSpan.FromSeconds(10);
        await harness.Start();
        var saga = harness.GetSagaStateMachineHarness<ReinterpretationStateMachine, ReinterpretationState>();
        var ids = NewIds();

        await harness.Bus.Publish(new InterpretationFinished(ids.Run, ids.Form, false, null, "The address did not open.", ids.Process));
        await Task.Delay(100);
        await harness.Bus.Publish(new ReinterpretationStarted(ids.Process, ids.Form, ids.Report, ids.Run, ids.Previous, FreezeMode.Block));

        Assert.NotNull(await saga.Exists(ids.Process, m => m.Failed));
        Assert.True(await harness.Published.Any<UnfreezeFormFill>(m => m.Context.Message.ProcessId == ids.Process));
    }

    [Fact]
    public async Task A_run_outside_any_process_is_ignored()
    {
        var (provider, harness, saga) = await StartAsync();
        await using var _ = provider;

        await harness.Bus.Publish(new InterpretationFinished(Guid.NewGuid(), Guid.NewGuid(), true, Guid.NewGuid(), "Finished."));

        Assert.True(await harness.Consumed.Any<InterpretationFinished>());
        Assert.False(await saga.Created.Any());
        Assert.False(await harness.Published.Any<UnfreezeFormFill>());
    }

    [Fact]
    public async Task Rejecting_the_draft_unfreezes_without_migrating()
    {
        var (provider, harness, saga) = await StartAsync();
        await using var _ = provider;
        var ids = NewIds();

        await ReachReviewAsync(harness, saga, ids);
        await harness.Bus.Publish(new ReinterpretationRejected(ids.Process, "wrong fields"));

        Assert.NotNull(await saga.Exists(ids.Process, m => m.Rejected));
        Assert.True(await harness.Published.Any<UnfreezeFormFill>(m => m.Context.Message.ProcessId == ids.Process && m.Context.Message.HandledReportId == null));
        Assert.False(await harness.Published.Any<ProposeMigration>());
    }

    [Fact]
    public async Task Nobody_reviewing_in_time_unfreezes_the_form()
    {
        var (provider, harness, saga) = await StartAsync(review: TimeSpan.FromSeconds(1));
        await using var _ = provider;
        var ids = NewIds();

        await ReachReviewAsync(harness, saga, ids);

        Assert.NotNull(await saga.Exists(ids.Process, m => m.TimedOut));
        Assert.True(await harness.Published.Any<UnfreezeFormFill>(m => m.Context.Message.ProcessId == ids.Process));
    }

    [Fact]
    public async Task A_failed_publish_compensates_and_changes_nothing()
    {
        var (provider, harness, saga) = await StartAsync(failPublish: true);
        await using var _ = provider;
        var ids = NewIds();

        await ReachReviewAsync(harness, saga, ids);
        await harness.Bus.Publish(new DraftAccepted(ids.Process));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.Migrating));
        await harness.Bus.Publish(new MigrationProposed(ids.Process, 1));
        Assert.NotNull(await saga.Exists(ids.Process, m => m.AwaitingMigrationReview));
        await harness.Bus.Publish(new MigrationAccepted(ids.Process, []));

        Assert.NotNull(await saga.Exists(ids.Process, m => m.Failed));
        Assert.True(await harness.Published.Any<UnfreezeFormFill>(m => m.Context.Message.ProcessId == ids.Process && m.Context.Message.HandledReportId == null));
        var instance = saga.Sagas.Contains(ids.Process);
        Assert.NotNull(instance);
        Assert.Contains("database is gone", instance!.FailureReason);
    }
}
