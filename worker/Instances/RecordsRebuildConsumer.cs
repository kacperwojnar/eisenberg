using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Instances;

/// <summary>
/// Rebuilds one organization's records against one published model. The endpoint runs inside the EF
/// outbox: the records, the <see cref="RecordRebuild"/> row and the <see cref="OrganizationRecordsRebuilt"/>
/// event commit together, and the inbox drops a redelivered message. The request id is a second key,
/// so the same request published twice is rebuilt once. Failures are retried with delayed redelivery
/// (see <see cref="WorkerMessaging"/>); when those run out, <see cref="RecordsRebuildFaultConsumer"/> records it.
/// </summary>
sealed class RecordsRebuildConsumer(EisenbergDb db, InstanceBuilder instances, ILogger<RecordsRebuildConsumer> logger) : IConsumer<OrganizationRecordsRebuildRequested>
{
    public async Task Consume(ConsumeContext<OrganizationRecordsRebuildRequested> context)
    {
        var request = context.Message;
        var cancellationToken = context.CancellationToken;
        var earlier = await db.RecordRebuilds.SingleOrDefaultAsync(r => r.RequestId == request.RequestId, cancellationToken);
        if (Rebuilds.AlreadyFinished(earlier))
        {
            logger.LogInformation("Rebuild {RequestId} already finished", request.RequestId);
            return;
        }

        var form = await db.Forms.Where(f => f.Id == request.FormId).Select(f => new { f.PublishedModelId, f.ArchivedAt }).SingleOrDefaultAsync(cancellationToken);
        var receives = await db.FormPublications.AnyAsync(p => p.FormId == request.FormId && p.OrganizationId == request.OrganizationId, cancellationToken);
        var stale = form?.ArchivedAt is not null || Rebuilds.IsStale(request, form?.PublishedModelId, receives);

        // The lock is held on this connection for the whole build. EF must not return the connection
        // to the pool between the lock and the unlock.
        await db.Database.OpenConnectionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock({RebuildLock.Key(request.OrganizationId, request.ModelId)})", cancellationToken);
        try
        {
            var count = 0;
            if (!stale)
            {
                await instances.StageRebuildAsync(db, request.OrganizationId, request.ModelId, cancellationToken);
                count = InstanceBuilder.Staged(db, request.OrganizationId, request.ModelId);
            }
            var status = stale ? RebuildStatus.Skipped : RebuildStatus.Done;
            RecordsRebuildFaultConsumer.Record(db, earlier, request, status, null);
            KafkaOutbox.Enqueue(db, KafkaTopics.Records, request.OrganizationId.ToString(), DomainEventTypes.RecordsRebuilt,
                new RecordsRebuiltFact(request.RequestId, request.OrganizationId, request.FormId, request.ModelId, status, count));
            if (status == RebuildStatus.Done)
                Usage.Record(db, "records-rebuild", request.OrganizationId, null);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Rebuild {RequestId} for organization {OrganizationId}: {Status}, {Count} records", request.RequestId, request.OrganizationId, status, count);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock({RebuildLock.Key(request.OrganizationId, request.ModelId)})", CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }
}

/// <summary>Every retry of a rebuild failed. Keep the failure where the admin can see it.</summary>
sealed class RecordsRebuildFaultConsumer(EisenbergDb db) : IConsumer<Fault<OrganizationRecordsRebuildRequested>>
{
    public async Task Consume(ConsumeContext<Fault<OrganizationRecordsRebuildRequested>> context)
    {
        var request = context.Message.Message;
        var row = await db.RecordRebuilds.SingleOrDefaultAsync(r => r.RequestId == request.RequestId, context.CancellationToken);
        if (Rebuilds.AlreadyFinished(row)) return;
        var error = context.Message.Exceptions.FirstOrDefault()?.Message ?? "unknown error";
        Record(db, row, request, RebuildStatus.Failed, error);
        await context.Publish(new AdminNotice(NewId.NextGuid(), "rebuild-failed", $"Rebuilding records failed after every retry: {Trim(error)}", request.FormId, null, null), context.CancellationToken);
        await db.SaveChangesAsync(context.CancellationToken);
    }

    public static void Record(EisenbergDb db, RecordRebuild? row, OrganizationRecordsRebuildRequested request, string status, string? error)
    {
        if (row is null)
        {
            row = new RecordRebuild
            {
                RequestId = request.RequestId,
                OrganizationId = request.OrganizationId,
                FormId = request.FormId,
                ModelId = request.ModelId
            };
            db.RecordRebuilds.Add(row);
        }
        row.Status = status;
        row.Attempts++;
        row.Error = error is null ? null : Trim(error);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.Version = Guid.NewGuid();
    }

    private static string Trim(string text) => text.Length > 500 ? text[..500] : text;
}
