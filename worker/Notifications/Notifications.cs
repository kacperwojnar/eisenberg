using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Notifications;

/// <summary>Stores admin notices for the overview page. Every producer publishes the same contract.</summary>
sealed class AdminNoticeConsumer(EisenbergDb db) : IConsumer<AdminNotice>
{
    public async Task Consume(ConsumeContext<AdminNotice> context)
    {
        var notice = context.Message;
        if (await db.AdminNotices.AnyAsync(n => n.Id == notice.Id, context.CancellationToken))
            return;
        db.AdminNotices.Add(new AdminNoticeRow
        {
            Id = notice.Id,
            Kind = notice.Kind,
            Text = notice.Text,
            FormId = notice.FormId,
            RunId = notice.RunId,
            ProcessId = notice.ProcessId,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(context.CancellationToken);
    }
}

/// <summary>When a run starts waiting for sign-in, schedule its deadline.</summary>
sealed class SignInDeadlineScheduler : IConsumer<InterpretationWaitingForSignIn>
{
    public Task Consume(ConsumeContext<InterpretationWaitingForSignIn> context) =>
        context.SchedulePublish(context.Message.Deadline.UtcDateTime, new SignInDeadlinePassed(context.Message.RunId, context.Message.WaitingSince), context.CancellationToken);
}

static class SignInDeadline
{
    /// <summary>
    /// The delayed-message scheduler cannot cancel, so the deadline is ignored unless the run is still
    /// in the same wait: still waiting, not confirmed, and waiting since the same moment.
    /// </summary>
    public static bool StillWaiting(InterpretationRun? run, DateTimeOffset waitingSince) =>
        run is { Status: RunStatus.WaitingForSignIn, SignInConfirmed: false, WaitingForSignInSince: { } since } &&
        (since - waitingSince).Duration() < TimeSpan.FromMilliseconds(1);
}

/// <summary>Listener one of the deadline: the live view is no longer usable, so stop offering it.</summary>
sealed class LiveViewCloser(EisenbergDb db) : IConsumer<SignInDeadlinePassed>
{
    public async Task Consume(ConsumeContext<SignInDeadlinePassed> context)
    {
        var run = await db.InterpretationRuns.SingleOrDefaultAsync(r => r.Id == context.Message.RunId, context.CancellationToken);
        if (!SignInDeadline.StillWaiting(run, context.Message.WaitingSince)) return;
        run!.LiveViewUrl = null;
        run.StatusText = "Nobody signed in within 15 minutes. The remote browser session has ended.";
        await db.SaveChangesAsync(context.CancellationToken);
    }
}

/// <summary>Listener two of the deadline: tell the admin.</summary>
sealed class SignInDeadlineNotifier(EisenbergDb db) : IConsumer<SignInDeadlinePassed>
{
    public async Task Consume(ConsumeContext<SignInDeadlinePassed> context)
    {
        var run = await db.InterpretationRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == context.Message.RunId, context.CancellationToken);
        // Skip when the admin signed in: the flag is still set, or a later wait has begun (which only
        // happens after a sign-in let the run continue).
        if (run is null || run.SignInConfirmed ||
            run.WaitingForSignInSince is { } since && since > context.Message.WaitingSince.AddMilliseconds(1))
            return;
        var address = await db.Forms.Where(f => f.Id == run.FormId).Select(f => f.Address).SingleOrDefaultAsync(context.CancellationToken) ?? "";
        // A deterministic id, so the second listener's run or a redelivery cannot add the notice twice.
        var id = NewIdFor(run.Id, context.Message.WaitingSince);
        await context.Publish(new AdminNotice(id, "sign-in-missed", $"Nobody signed in to {address} in time, so the interpretation run could not continue.", run.FormId, run.Id, null), context.CancellationToken);
        await db.SaveChangesAsync(context.CancellationToken);
    }

    private static Guid NewIdFor(Guid runId, DateTimeOffset since)
    {
        var bytes = runId.ToByteArray();
        var ticks = BitConverter.GetBytes(since.UtcTicks / 10_000);
        for (var i = 0; i < 8; i++) bytes[8 + i] ^= ticks[i];
        return new Guid(bytes);
    }
}

/// <summary>Listener one of a rebuild: the change feed the records page and the extension poll.</summary>
sealed class RecordsChangeFeed(EisenbergDb db) : IConsumer<OrganizationRecordsRebuilt>
{
    public async Task Consume(ConsumeContext<OrganizationRecordsRebuilt> context)
    {
        var message = context.Message;
        if (message.Status != RebuildStatus.Done) return;
        db.RecordsChanges.Add(new RecordsChange
        {
            OrganizationId = message.OrganizationId,
            FormId = message.FormId,
            ModelId = message.ModelId,
            Reason = "rebuilt",
            ChangedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(context.CancellationToken);
    }
}

/// <summary>Listener two of a rebuild: the admin audit log.</summary>
sealed class RecordsAudit(EisenbergDb db) : IConsumer<OrganizationRecordsRebuilt>
{
    public async Task Consume(ConsumeContext<OrganizationRecordsRebuilt> context)
    {
        var message = context.Message;
        var organization = await db.Organizations.Where(o => o.Id == message.OrganizationId).Select(o => o.Name).SingleOrDefaultAsync(context.CancellationToken) ?? "";
        db.AuditEntries.Add(new AuditEntry
        {
            Id = NewId.NextGuid(),
            At = DateTimeOffset.UtcNow,
            Kind = "records-rebuilt",
            Text = message.Status == RebuildStatus.Done
                ? $"Rebuilt {message.RecordCount} record(s) for {organization}."
                : $"Skipped a rebuild for {organization}: the publication it was for has changed.",
            OrganizationId = message.OrganizationId,
            FormId = message.FormId
        });
        await db.SaveChangesAsync(context.CancellationToken);
    }
}
