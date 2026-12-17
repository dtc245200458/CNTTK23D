using System.ComponentModel.DataAnnotations;
using Document.Contracts;

namespace Notification.Service.Entities;

public sealed class NotificationEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid EventId { get; set; }

    public Guid DocumentId { get; set; }

    [Required]
    [MaxLength(100)]
    public string EventType { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string Recipient { get; set; } = string.Empty;

    [Required]
    [MaxLength(300)]
    public string Title { get; set; } = string.Empty;

    [Required]
    [MaxLength(2000)]
    public string Message { get; set; } = string.Empty;

    public NotificationChannel Channel { get; set; } = NotificationChannel.InApp;

    public bool IsRead { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }
}
