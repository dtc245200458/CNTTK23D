namespace Document.Contracts.Dtos;

public sealed record ApiErrorResponse(
    string Error,
    string Code,
    string? Detail,
    string TraceId);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages);

public sealed record CreateDocumentRequest(
    string Title,
    string Content,
    string? Category = "Hành chính",
    DocumentPriority Priority = DocumentPriority.Normal,
    string? Tags = null,
    string? Creator = null,
    string? CreatedBy = null,
    string? Approver = null,
    DateTimeOffset? DueDate = null,
    string? IdempotencyKey = null);

public sealed record UpdateDocumentRequest(
    string Title,
    string Content,
    string? Category = null,
    DocumentPriority? Priority = null,
    string? Tags = null,
    string? Approver = null,
    DateTimeOffset? DueDate = null,
    string? PerformedBy = null,
    int? ExpectedVersion = null);

public sealed record TransitionDocumentRequest(
    string? PerformedBy = null,
    string? Note = null,
    string? Reason = null,
    int? ExpectedVersion = null,
    string? IdempotencyKey = null);

public sealed record CreateCommentRequest(
    string Author,
    string Content);

public sealed record DocumentDto(
    Guid Id,
    string Title,
    string Content,
    string Category,
    DocumentPriority Priority,
    string Tags,
    string Creator,
    string CreatedBy,
    string Approver,
    DocumentStatus Status,
    DateTimeOffset? DueDate,
    bool IsOverdue,
    string? RejectionReason,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? CompletedAt);

public sealed record DocumentHistoryDto(
    Guid HistoryId,
    Guid DocumentId,
    string Action,
    DocumentStatus? FromStatus,
    DocumentStatus ToStatus,
    string PerformedBy,
    string Note,
    DateTimeOffset Timestamp,
    int VersionAfter,
    string? IdempotencyKey);

public sealed record DocumentCommentDto(
    Guid CommentId,
    Guid DocumentId,
    string Author,
    string Content,
    DateTimeOffset CreatedAt);

public sealed record DocumentAttachmentDto(
    Guid AttachmentId,
    Guid DocumentId,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    string UploadedBy,
    DateTimeOffset UploadedAt);

public sealed record DocumentDetailDto(
    DocumentDto Document,
    IReadOnlyList<DocumentHistoryDto> History,
    IReadOnlyList<DocumentCommentDto> Comments,
    IReadOnlyList<DocumentAttachmentDto> Attachments);

public sealed record ApproverWorkloadDto(
    string Approver,
    int PendingCount,
    int ApprovedCount,
    int RejectedCount);

public sealed record DocumentStatsDto(
    int TotalCount,
    int DraftCount,
    int SubmittedCount,
    int ApprovedCount,
    int RejectedCount,
    int CancelledCount,
    int OverdueCount,
    int UrgentCount,
    double AverageApprovalMinutes,
    Dictionary<string, int> ByPriority,
    IReadOnlyList<ApproverWorkloadDto> ApproverWorkloads);

public sealed record OutboxMessageDto(
    Guid Id,
    Guid EventId,
    string EventType,
    string RoutingKey,
    string CorrelationId,
    OutboxStatus Status,
    int RetryCount,
    DateTimeOffset OccurredAt,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset? ProcessedAt,
    string? LastError);

public sealed record NotificationDto(
    Guid Id,
    Guid EventId,
    Guid DocumentId,
    string EventType,
    string Recipient,
    string Title,
    string Message,
    NotificationChannel Channel,
    bool IsRead,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);

public sealed record BroadcastNotificationRequest(
    IReadOnlyList<NotificationDto> Notifications);
