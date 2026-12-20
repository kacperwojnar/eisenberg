using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Notifications;

/// <summary>A finished rebuild, read from Kafka: the change feed and the audit log.</summary>
sealed class RecordsEventConsumer(EisenbergDb db) : IConsumer<DomainEvent>
{
    public async Task Consume(ConsumeContext<DomainEvent> context)
    {
        var message = context.Message;
        using var activity = TraceScope.Continue("kafka " + message.Type, message.TraceParent);
        TraceScope.CorrelationId = message.CorrelationId;
        TraceScope.TraceParent = message.TraceParent;
        if (message.Type != DomainEventTypes.RecordsRebuilt) return;
        if (await db.ProcessedKafkaEvents.AnyAsync(row => row.Id == message.Id, context.CancellationToken))
            return;

        var rebuilt = message.Payload<RecordsRebuiltFact>();
        if (rebuilt.Status == RebuildStatus.Done)
        {
            db.RecordsChanges.Add(new RecordsChange
            {
                OrganizationId = rebuilt.OrganizationId,
                FormId = rebuilt.FormId,
                ModelId = rebuilt.ModelId,
                Reason = "rebuilt",
                ChangedAt = DateTimeOffset.UtcNow
            });
        }
        var organization = await db.Organizations.Where(o => o.Id == rebuilt.OrganizationId).Select(o => o.Name).SingleOrDefaultAsync(context.CancellationToken) ?? "";
        db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.NewGuid(),
            At = DateTimeOffset.UtcNow,
            Kind = "records-rebuilt",
            Text = rebuilt.Status == RebuildStatus.Done
                ? $"Rebuilt {rebuilt.RecordCount} record(s) for {organization}."
                : $"Skipped a rebuild for {organization}: the publication it was for has changed.",
            OrganizationId = rebuilt.OrganizationId,
            FormId = rebuilt.FormId
        });
        db.ProcessedKafkaEvents.Add(new ProcessedKafkaEvent { Id = message.Id, ProcessedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(context.CancellationToken);
    }
}
