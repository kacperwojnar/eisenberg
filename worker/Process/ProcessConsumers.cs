using System.Text.Json;
using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Process;

// The steps of the reinterpretation process that touch data. Each runs inside the EF outbox, so its
// writes and the event it publishes commit together, and each is safe to receive twice.

/// <summary>Works out, per organization, how the records would look under the draft. Changes no records.</summary>
sealed class ProposeMigrationConsumer(EisenbergDb db, ILogger<ProposeMigrationConsumer> logger) : IConsumer<ProposeMigration>
{
    public async Task Consume(ConsumeContext<ProposeMigration> context)
    {
        var message = context.Message;
        var cancellationToken = context.CancellationToken;
        var existing = await db.RecordMigrations.CountAsync(m => m.ProcessId == message.ProcessId, cancellationToken);
        if (existing > 0)
        {
            await context.Publish(new MigrationProposed(message.ProcessId, existing), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var draft = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(m => m.Id == message.ToModelId, cancellationToken)
            ?? throw new InvalidOperationException("The draft model no longer exists.");
        var lists = await db.ChoiceLists.AsNoTracking().Where(l => l.ModelId == draft.Id).ToListAsync(cancellationToken);
        var target = FormRuntime.Parse(draft.ModelJson, lists.Select(l => (l.Id.ToString(), l.IsComplete, l.ChoicesJson)));
        var organizationIds = await db.FormPublications.Where(p => p.FormId == message.FormId).Select(p => p.OrganizationId).ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        foreach (var organizationId in organizationIds)
        {
            var instances = message.FromModelId is Guid from
                ? await db.Instances.AsNoTracking().Where(i => i.OrganizationId == organizationId && i.ModelId == from).OrderBy(i => i.CreatedAt).ToListAsync(cancellationToken)
                : [];
            var result = RecordMigrations.Migrate(target, instances);
            db.RecordMigrations.Add(new RecordMigration
            {
                Id = NewId.NextGuid(),
                ProcessId = message.ProcessId,
                OrganizationId = organizationId,
                FromModelId = message.FromModelId,
                ToModelId = message.ToModelId,
                Status = MigrationStatus.Proposed,
                BeforeJson = RecordMigrations.Snapshot(instances),
                AfterJson = RecordMigrations.Serialize(result.Kept),
                ProblemsJson = RecordMigrations.Serialize(result.Problems),
                KeptCount = result.Kept.Count,
                DroppedCount = result.Dropped,
                CreatedAt = now
            });
        }
        await context.Publish(new MigrationProposed(message.ProcessId, organizationIds.Count), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Proposed record migrations for {Count} organizations in process {ProcessId}", organizationIds.Count, message.ProcessId);
    }
}

/// <summary>
/// Publishes the draft and applies every accepted migration in one transaction, so no organization can
/// end up on the new model while another is still on the old one. Skipped organizations are rebuilt
/// from their documents through the usual rebuild request.
/// </summary>
sealed class ApplyReinterpretationConsumer(EisenbergDb db, ILogger<ApplyReinterpretationConsumer> logger) : IConsumer<ApplyReinterpretation>
{
    public async Task Consume(ConsumeContext<ApplyReinterpretation> context)
    {
        var message = context.Message;
        var cancellationToken = context.CancellationToken;
        var form = await db.Forms.Include(f => f.Publications).SingleOrDefaultAsync(f => f.Id == message.FormId, cancellationToken)
            ?? throw new InvalidOperationException("The form no longer exists.");
        var model = await db.ModelVersions.SingleOrDefaultAsync(m => m.Id == message.ModelId && m.FormId == form.Id, cancellationToken)
            ?? throw new InvalidOperationException("The draft model no longer exists.");
        var migrations = await db.RecordMigrations.Where(m => m.ProcessId == message.ProcessId).ToListAsync(cancellationToken);

        if (form.PublishedModelId == model.Id && migrations.All(m => m.Status != MigrationStatus.Proposed))
        {
            // Already applied by an earlier delivery.
            await context.Publish(new ReinterpretationPublished(message.ProcessId, form.Id, model.Id), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }
        if (form.FillFrozenByProcessId != message.ProcessId)
            throw new InvalidOperationException("The form is no longer held by this process.");

        var now = DateTimeOffset.UtcNow;
        var skip = message.SkipOrganizationIds.ToHashSet();
        var organizationIds = form.Publications.Select(p => p.OrganizationId).ToList();
        foreach (var migration in migrations.Where(m => m.Status == MigrationStatus.Proposed))
        {
            if (skip.Contains(migration.OrganizationId))
            {
                migration.Status = MigrationStatus.Skipped;
                await context.Publish(new OrganizationRecordsRebuildRequested(NewId.NextGuid(), migration.OrganizationId, form.Id, model.Id), cancellationToken);
                continue;
            }
            foreach (var record in RecordMigrations.ReadMigrated(migration.AfterJson))
            {
                db.Instances.Add(new FormInstance
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = migration.OrganizationId,
                    ModelId = model.Id,
                    TypeName = record.TypeName,
                    SubclassName = record.SubclassName,
                    Label = record.Label,
                    ValuesJson = JsonSerializer.Serialize(record.Values),
                    SourcesJson = record.SourcesJson,
                    Generated = record.Generated,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            migration.Status = MigrationStatus.Applied;
            migration.AppliedAt = now;
            db.RecordsChanges.Add(new RecordsChange { OrganizationId = migration.OrganizationId, FormId = form.Id, ModelId = model.Id, Reason = "migrated", ChangedAt = now });
        }

        Publication.Apply(db, form, model, organizationIds, now);
        await context.Publish(new ReinterpretationPublished(message.ProcessId, form.Id, model.Id), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Process {ProcessId} published model {ModelId} for {Count} organizations", message.ProcessId, model.Id, organizationIds.Count);
    }
}

/// <summary>Ends a freeze, after completion or as compensation. Marks the report handled only on completion.</summary>
sealed class UnfreezeFormFillConsumer(EisenbergDb db) : IConsumer<UnfreezeFormFill>
{
    public async Task Consume(ConsumeContext<UnfreezeFormFill> context)
    {
        var message = context.Message;
        var cancellationToken = context.CancellationToken;
        var form = await db.Forms.SingleOrDefaultAsync(f => f.Id == message.FormId, cancellationToken);
        if (form is not null && form.FillFrozenByProcessId == message.ProcessId)
        {
            form.FillFrozenByProcessId = null;
            form.FillFrozenAt = null;
            form.FillFrozenMode = null;
        }
        if (message.HandledReportId is Guid reportId)
        {
            var report = await db.FormChangeReports.SingleOrDefaultAsync(r => r.Id == reportId, cancellationToken);
            if (report is not null) report.HandledAt ??= DateTimeOffset.UtcNow;
        }
        var proposed = await db.RecordMigrations.Where(m => m.ProcessId == message.ProcessId && m.Status == MigrationStatus.Proposed).ToListAsync(cancellationToken);
        foreach (var migration in proposed)
            migration.Status = MigrationStatus.Discarded;
        await db.SaveChangesAsync(cancellationToken);
    }
}
