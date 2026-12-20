using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Notifications;

/// <summary>Form and interpretation facts from Kafka, written to the admin audit log.</summary>
sealed class FormsEventConsumer(EisenbergDb db) : IConsumer<DomainEvent>
{
    public async Task Consume(ConsumeContext<DomainEvent> context)
    {
        var message = context.Message;
        using var activity = TraceScope.Continue("kafka " + message.Type, message.TraceParent);
        TraceScope.CorrelationId = message.CorrelationId;
        TraceScope.TraceParent = message.TraceParent;
        if (message.Type is not (DomainEventTypes.ModelPublished or DomainEventTypes.FormArchived or DomainEventTypes.InterpretationFinished))
            return;
        if (await db.ProcessedKafkaEvents.AnyAsync(row => row.Id == message.Id, context.CancellationToken))
            return;

        var (kind, text, formId) = message.Type switch
        {
            DomainEventTypes.ModelPublished => ("model-published", "A form model was published.", message.Payload<ModelPublished>().FormId),
            DomainEventTypes.FormArchived => ("form-archived", "A form was archived.", message.Payload<FormArchivedFact>().FormId),
            _ => ("interpretation-finished", message.Payload<InterpretationFinishedFact>().StatusText, message.Payload<InterpretationFinishedFact>().FormId)
        };
        db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.NewGuid(),
            At = DateTimeOffset.UtcNow,
            Kind = kind,
            Text = text,
            FormId = formId
        });
        db.ProcessedKafkaEvents.Add(new ProcessedKafkaEvent { Id = message.Id, ProcessedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(context.CancellationToken);
    }
}
