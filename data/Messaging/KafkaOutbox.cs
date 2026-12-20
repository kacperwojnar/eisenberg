using System.Text.Json;
using Eisenberg.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Data;

/// <summary>A domain event waiting to be produced to Kafka. Written in the same save as the change that caused it.</summary>
public sealed class KafkaOutboxMessage
{
    public Guid Id { get; set; }
    public string Topic { get; set; } = "";
    public string Key { get; set; } = "";
    public string Type { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public string? CorrelationId { get; set; }
    public string? TraceParent { get; set; }
}

/// <summary>An event this process has already handled. Kafka delivers at least once.</summary>
public sealed class ProcessedKafkaEvent
{
    public Guid Id { get; set; }
    public DateTimeOffset ProcessedAt { get; set; }
}

public static class KafkaOutbox
{
    public static KafkaOutboxMessage Enqueue(DbContext db, string topic, string key, string type, object payload)
    {
        var row = new KafkaOutboxMessage
        {
            Id = Guid.NewGuid(),
            Topic = topic,
            Key = key,
            Type = type,
            PayloadJson = JsonSerializer.Serialize(payload),
            CreatedAt = DateTimeOffset.UtcNow,
            CorrelationId = TraceScope.CorrelationId,
            TraceParent = TraceScope.TraceParent
        };
        db.Set<KafkaOutboxMessage>().Add(row);
        return row;
    }

    public static DomainEvent ToEvent(KafkaOutboxMessage row) =>
        new(row.Id, row.Type, row.Key, row.PayloadJson, row.CreatedAt, row.CorrelationId, row.TraceParent);
}
