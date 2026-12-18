using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Process;

/// <summary>Stops the queued runs of an archived form. Runs already in progress finish on their own.</summary>
sealed class FormArchivedConsumer(EisenbergDb db, ILogger<FormArchivedConsumer> logger) : IConsumer<FormArchived>
{
    public async Task Consume(ConsumeContext<FormArchived> context)
    {
        var message = context.Message;
        var queued = await db.InterpretationRuns
            .Where(r => r.FormId == message.FormId && r.Status == RunStatus.Queued)
            .ToListAsync(context.CancellationToken);
        foreach (var run in queued)
            Stop(run, message.ArchivedAt);
        await db.SaveChangesAsync(context.CancellationToken);
        logger.LogInformation("Form {FormId} archived; stopped {Count} queued runs", message.FormId, queued.Count);
    }

    private static void Stop(InterpretationRun run, DateTimeOffset at)
    {
        run.Status = RunStatus.Failed;
        run.StatusText = "The form was archived before this run started.";
        run.FinishedAt = at;
    }
}
