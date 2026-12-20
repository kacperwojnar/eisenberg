using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Worker.Instances;

/// <summary>
/// A document was read or removed. Ask for every published form of that organization to be rebuilt.
/// The event id is stored so a second delivery does not enqueue the rebuilds again.
/// </summary>
sealed class DocumentEventConsumer(EisenbergDb db, ILogger<DocumentEventConsumer> logger) : IConsumer<DomainEvent>
{
    public async Task Consume(ConsumeContext<DomainEvent> context)
    {
        var message = context.Message;
        using var activity = TraceScope.Continue("kafka " + message.Type, message.TraceParent);
        TraceScope.CorrelationId = message.CorrelationId;
        TraceScope.TraceParent = message.TraceParent;
        if (message.Type is not (DomainEventTypes.DocumentRead or DomainEventTypes.DocumentRemoved))
            return;
        if (await db.ProcessedKafkaEvents.AnyAsync(row => row.Id == message.Id, context.CancellationToken))
            return;

        var organizationId = message.Type == DomainEventTypes.DocumentRead
            ? message.Payload<DocumentRead>().OrganizationId
            : message.Payload<DocumentRemoved>().OrganizationId;
        foreach (var request in await Rebuilds.ForOrganizationAsync(db, organizationId, context.CancellationToken))
            await context.Publish(request, context.CancellationToken);
        db.ProcessedKafkaEvents.Add(new ProcessedKafkaEvent { Id = message.Id, ProcessedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(context.CancellationToken);
        logger.LogInformation("Queued record rebuilds for organization {OrganizationId} after {Type}", organizationId, message.Type);
    }
}
