using System.Text.Json;

namespace Eisenberg.Contracts;

/// <summary>
/// One fact on the Kafka log. RabbitMQ still carries commands, the saga and delayed messages.
/// Kafka carries facts that more than one service may read later. The key keeps one organization's
/// or one form's events in order.
/// </summary>
public sealed record DomainEvent(Guid Id, string Type, string Key, string PayloadJson, DateTimeOffset At, string? CorrelationId = null, string? TraceParent = null)
{
    public T Payload<T>() => JsonSerializer.Deserialize<T>(PayloadJson)
        ?? throw new InvalidOperationException($"The {Type} event has no payload.");
}

public static class DomainEventTypes
{
    public const string DocumentRead = "document-read";
    public const string DocumentRemoved = "document-removed";
    public const string ModelPublished = "model-published";
    public const string FormArchived = "form-archived";
    public const string RecordsRebuilt = "records-rebuilt";
    public const string InterpretationFinished = "interpretation-finished";
}

public static class KafkaTopics
{
    public const string Documents = "eisenberg.documents";
    public const string Forms = "eisenberg.forms";
    public const string Records = "eisenberg.records";
    public const string Interpretation = "eisenberg.interpretation";
}

public sealed record DocumentRead(Guid FileId, Guid OrganizationId);

public sealed record DocumentRemoved(Guid FileId, Guid OrganizationId);

public sealed record ModelPublished(Guid FormId, Guid ModelId, Guid[] OrganizationIds);

public sealed record FormArchivedFact(Guid FormId, DateTimeOffset ArchivedAt);

public sealed record RecordsRebuiltFact(Guid RequestId, Guid OrganizationId, Guid FormId, Guid ModelId, string Status, int RecordCount);

public sealed record InterpretationFinishedFact(Guid RunId, Guid FormId, bool Succeeded, Guid? DraftModelId, string StatusText);
