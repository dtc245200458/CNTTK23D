using System.ComponentModel.DataAnnotations;
using Document.Contracts;

namespace Document.Api.Entities;

public sealed class OutboxMessageEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid EventId { get; set; }

    [Required]
    [MaxLength(100)]
    public string EventType { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string RoutingKey { get; set; } = string.Empty;

    [Required]
    public string PayloadJson { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string CorrelationId { get; set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; set; }

    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;

    public int RetryCount { get; set; }

    public DateTimeOffset? NextAttemptAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    [MaxLength(2000)]
    public string? LastError { get; set; }
}
