using System.ComponentModel.DataAnnotations;
using Document.Contracts;

namespace Document.Api.Entities;

public sealed class DocumentEntity
{
    [Key]
    public Guid Id { get; set; }

    [Required]
    [MaxLength(250)]
    public string Title { get; set; } = string.Empty;

    [Required]
    public string Content { get; set; } = string.Empty;

    [Required]
    [MaxLength(80)]
    public string Category { get; set; } = "Hành chính";

    public DocumentPriority Priority { get; set; } = DocumentPriority.Normal;

    [MaxLength(300)]
    public string Tags { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string Creator { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string Approver { get; set; } = "truong.phong.hc";

    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;

    public DateTimeOffset? DueDate { get; set; }

    [MaxLength(1000)]
    public string? RejectionReason { get; set; }

    [ConcurrencyCheck]
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? SubmittedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public bool IsDeleted { get; set; }

    public List<DocumentHistoryEntity> History { get; set; } = [];
    public List<DocumentCommentEntity> Comments { get; set; } = [];
    public List<DocumentAttachmentEntity> Attachments { get; set; } = [];
}

public sealed class DocumentHistoryEntity
{
    [Key]
    public Guid HistoryId { get; set; }

    public Guid DocumentId { get; set; }

    [Required]
    [MaxLength(50)]
    public string Action { get; set; } = string.Empty;

    public DocumentStatus? FromStatus { get; set; }

    public DocumentStatus ToStatus { get; set; }

    [Required]
    [MaxLength(100)]
    public string PerformedBy { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string Note { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; }

    public int VersionAfter { get; set; }

    [MaxLength(120)]
    public string? IdempotencyKey { get; set; }

    public DocumentEntity? Document { get; set; }
}

public sealed class DocumentCommentEntity
{
    [Key]
    public Guid CommentId { get; set; }

    public Guid DocumentId { get; set; }

    [Required]
    [MaxLength(100)]
    public string Author { get; set; } = string.Empty;

    [Required]
    [MaxLength(2000)]
    public string Content { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DocumentEntity? Document { get; set; }
}

public sealed class DocumentAttachmentEntity
{
    [Key]
    public Guid AttachmentId { get; set; }

    public Guid DocumentId { get; set; }

    [Required]
    [MaxLength(255)]
    public string FileName { get; set; } = string.Empty;

    [Required]
    [MaxLength(255)]
    public string StoredFileName { get; set; } = string.Empty;

    [Required]
    [MaxLength(150)]
    public string ContentType { get; set; } = "application/octet-stream";

    public long FileSizeBytes { get; set; }

    [Required]
    [MaxLength(100)]
    public string UploadedBy { get; set; } = string.Empty;

    public DateTimeOffset UploadedAt { get; set; }

    public DocumentEntity? Document { get; set; }
}
