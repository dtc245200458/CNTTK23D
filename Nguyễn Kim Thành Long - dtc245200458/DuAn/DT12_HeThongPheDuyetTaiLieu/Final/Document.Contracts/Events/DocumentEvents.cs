namespace Document.Contracts.Events;

public sealed record DocumentDomainEvent(
    Guid EventId,
    string EventType,
    Guid DocumentId,
    string Title,
    DocumentStatus? FromStatus,
    DocumentStatus ToStatus,
    string Creator,
    string Approver,
    string PerformedBy,
    string Note,
    int Version,
    DocumentPriority Priority,
    DateTimeOffset OccurredAt,
    string CorrelationId);
