using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Api.Data;
using Document.Api.Entities;
using Document.Contracts;
using Document.Contracts.Dtos;
using Document.Contracts.Events;
using Microsoft.EntityFrameworkCore;

namespace Document.Api.Services;

public sealed class DocumentService(
    DocumentDbContext db,
    FileStorageService fileStorage,
    IConfiguration configuration) : IDocumentService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private bool PreventSelfApproval =>
        !bool.TryParse(configuration["Workflow:PreventSelfApproval"], out var val) || val;

    public async Task<(DocumentDto Document, bool CreatedNew)> CreateAsync(
        CreateDocumentRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct)
    {
        var effectiveKey = FirstNonEmpty(idempotencyKey, request.IdempotencyKey);
        if (!string.IsNullOrWhiteSpace(effectiveKey))
        {
            var existingHistory = await db.DocumentHistories
                .AsNoTracking()
                .FirstOrDefaultAsync(h => h.Action == "Created" && h.IdempotencyKey == effectiveKey, ct);

            if (existingHistory is not null)
            {
                var existingDoc = await db.Documents
                    .AsNoTracking()
                    .FirstOrDefaultAsync(d => d.Id == existingHistory.DocumentId, ct);

                if (existingDoc is not null)
                {
                    return (MapToDto(existingDoc), false);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new BusinessValidationException("Tiêu đề tài liệu (Title) không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(request.Content))
        {
            throw new BusinessValidationException("Nội dung tài liệu (Content) không được để trống.");
        }

        var creator = FirstNonEmpty(request.Creator, request.CreatedBy) ?? "nguyen.kim.thanh.long";
        var approver = FirstNonEmpty(request.Approver) ?? "truong.phong.hc";
        var category = FirstNonEmpty(request.Category) ?? "Hành chính";
        var now = DateTimeOffset.UtcNow;

        var entity = new DocumentEntity
        {
            Id = Guid.NewGuid(),
            Title = request.Title.Trim(),
            Content = request.Content.Trim(),
            Category = category,
            Priority = request.Priority,
            Tags = request.Tags?.Trim() ?? string.Empty,
            Creator = creator,
            Approver = approver,
            Status = DocumentStatus.Draft,
            DueDate = request.DueDate,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Documents.Add(entity);

        AddHistoryAndOutbox(
            entity,
            action: "Created",
            fromStatus: null,
            toStatus: DocumentStatus.Draft,
            performedBy: creator,
            note: "Tạo mới tài liệu bản nháp.",
            routingKey: EventBusConstants.RoutingKeys.Created,
            eventType: "DocumentCreated",
            correlationId: correlationId,
            idempotencyKey: effectiveKey,
            timestamp: now);

        await SaveChangesWithConcurrencyAsync(ct);
        return (MapToDto(entity), true);
    }

    public async Task<PagedResult<DocumentDto>> QueryAsync(DocumentFilterQuery query, CancellationToken ct)
    {
        var q = BuildFilteredQuery(query);

        var totalCount = await q.CountAsync(ct);
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);

        var isAsc = string.Equals(query.SortDir, "asc", StringComparison.OrdinalIgnoreCase);
        q = (query.SortBy?.ToLowerInvariant()) switch
        {
            "title" => isAsc ? q.OrderBy(d => d.Title) : q.OrderByDescending(d => d.Title),
            "createdat" => isAsc ? q.OrderBy(d => d.CreatedAt) : q.OrderByDescending(d => d.CreatedAt),
            "status" => isAsc ? q.OrderBy(d => d.Status) : q.OrderByDescending(d => d.Status),
            "priority" => isAsc ? q.OrderBy(d => d.Priority) : q.OrderByDescending(d => d.Priority),
            "duedate" => isAsc ? q.OrderBy(d => d.DueDate) : q.OrderByDescending(d => d.DueDate),
            _ => isAsc ? q.OrderBy(d => d.UpdatedAt) : q.OrderByDescending(d => d.UpdatedAt)
        };

        var items = await q
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<DocumentDto>(
            items.Select(MapToDto).ToList(),
            totalCount,
            page,
            pageSize,
            totalPages);
    }

    public async Task<DocumentDetailDto> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Documents
            .AsNoTracking()
            .Include(d => d.History.OrderBy(h => h.Timestamp))
            .Include(d => d.Comments.OrderBy(c => c.CreatedAt))
            .Include(d => d.Attachments.OrderByDescending(a => a.UploadedAt))
            .FirstOrDefaultAsync(d => d.Id == id, ct)
            ?? throw new ResourceNotFoundException($"Không tìm thấy tài liệu với Id '{id}'.");

        return new DocumentDetailDto(
            MapToDto(doc),
            doc.History.Select(MapHistory).ToList(),
            doc.Comments.Select(MapComment).ToList(),
            doc.Attachments.Select(MapAttachment).ToList());
    }

    public async Task<DocumentDto> UpdateAsync(
        Guid id,
        UpdateDocumentRequest request,
        int? ifMatchVersion,
        CancellationToken ct)
    {
        var doc = await FindDocumentForWriteAsync(id, ct);

        if (doc.Status != DocumentStatus.Draft)
        {
            throw new BusinessValidationException(
                $"Chỉ có thể chỉnh sửa tài liệu ở trạng thái Draft. Trạng thái hiện tại: {doc.Status}.");
        }

        EnsureExpectedVersion(doc, request.ExpectedVersion ?? ifMatchVersion);

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new BusinessValidationException("Tiêu đề tài liệu không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(request.Content))
        {
            throw new BusinessValidationException("Nội dung tài liệu không được để trống.");
        }

        var now = DateTimeOffset.UtcNow;
        var performedBy = FirstNonEmpty(request.PerformedBy) ?? doc.Creator;

        doc.Title = request.Title.Trim();
        doc.Content = request.Content.Trim();
        if (!string.IsNullOrWhiteSpace(request.Category))
        {
            doc.Category = request.Category.Trim();
        }
        if (request.Priority.HasValue)
        {
            doc.Priority = request.Priority.Value;
        }
        if (request.Tags is not null)
        {
            doc.Tags = request.Tags.Trim();
        }
        if (!string.IsNullOrWhiteSpace(request.Approver))
        {
            doc.Approver = request.Approver.Trim();
        }
        doc.DueDate = request.DueDate;
        doc.Version += 1;
        doc.UpdatedAt = now;

        db.DocumentHistories.Add(new DocumentHistoryEntity
        {
            HistoryId = Guid.NewGuid(),
            DocumentId = doc.Id,
            Action = "Updated",
            FromStatus = DocumentStatus.Draft,
            ToStatus = DocumentStatus.Draft,
            PerformedBy = performedBy,
            Note = "Cập nhật nội dung tài liệu.",
            Timestamp = now,
            VersionAfter = doc.Version
        });

        await SaveChangesWithConcurrencyAsync(ct);
        return MapToDto(doc);
    }

    public async Task DeleteAsync(Guid id, string? performedBy, int? expectedVersion, CancellationToken ct)
    {
        var doc = await FindDocumentForWriteAsync(id, ct);

        if (doc.Status != DocumentStatus.Draft)
        {
            throw new BusinessValidationException(
                $"Chỉ được phép xóa tài liệu ở trạng thái Draft. Trạng thái hiện tại: {doc.Status}.");
        }

        EnsureExpectedVersion(doc, expectedVersion);

        doc.IsDeleted = true;
        doc.Version += 1;
        doc.UpdatedAt = DateTimeOffset.UtcNow;

        await SaveChangesWithConcurrencyAsync(ct);
    }

    public Task<DocumentDto> SubmitAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct) =>
        TransitionAsync(
            id,
            request,
            ifMatchVersion,
            idempotencyKey,
            correlationId,
            allowedFrom: [DocumentStatus.Draft],
            targetStatus: DocumentStatus.Submitted,
            action: "Submitted",
            routingKey: EventBusConstants.RoutingKeys.Submitted,
            eventType: "DocumentSubmitted",
            defaultActorSelector: d => d.Creator,
            defaultNote: "Gửi tài liệu chờ phê duyệt.",
            requireNote: false,
            checkSelfApproval: false,
            ct);

    public Task<DocumentDto> ApproveAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct) =>
        TransitionAsync(
            id,
            request,
            ifMatchVersion,
            idempotencyKey,
            correlationId,
            allowedFrom: [DocumentStatus.Submitted],
            targetStatus: DocumentStatus.Approved,
            action: "Approved",
            routingKey: EventBusConstants.RoutingKeys.Approved,
            eventType: "DocumentApproved",
            defaultActorSelector: d => d.Approver,
            defaultNote: "Phê duyệt tài liệu.",
            requireNote: false,
            checkSelfApproval: true,
            ct);

    public Task<DocumentDto> RejectAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct) =>
        TransitionAsync(
            id,
            request,
            ifMatchVersion,
            idempotencyKey,
            correlationId,
            allowedFrom: [DocumentStatus.Submitted],
            targetStatus: DocumentStatus.Rejected,
            action: "Rejected",
            routingKey: EventBusConstants.RoutingKeys.Rejected,
            eventType: "DocumentRejected",
            defaultActorSelector: d => d.Approver,
            defaultNote: string.Empty,
            requireNote: true,
            checkSelfApproval: true,
            ct);

    public Task<DocumentDto> ReviseAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct) =>
        TransitionAsync(
            id,
            request,
            ifMatchVersion,
            idempotencyKey,
            correlationId,
            allowedFrom: [DocumentStatus.Rejected],
            targetStatus: DocumentStatus.Draft,
            action: "Revised",
            routingKey: EventBusConstants.RoutingKeys.Revised,
            eventType: "DocumentRevised",
            defaultActorSelector: d => d.Creator,
            defaultNote: "Mở lại bản nháp để chỉnh sửa và gửi duyệt lại.",
            requireNote: false,
            checkSelfApproval: false,
            ct);

    public Task<DocumentDto> CancelAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct) =>
        TransitionAsync(
            id,
            request,
            ifMatchVersion,
            idempotencyKey,
            correlationId,
            allowedFrom: [DocumentStatus.Draft, DocumentStatus.Submitted],
            targetStatus: DocumentStatus.Cancelled,
            action: "Cancelled",
            routingKey: EventBusConstants.RoutingKeys.Cancelled,
            eventType: "DocumentCancelled",
            defaultActorSelector: d => d.Creator,
            defaultNote: "Hủy quy trình phê duyệt tài liệu.",
            requireNote: false,
            checkSelfApproval: false,
            ct);

    public async Task<IReadOnlyList<DocumentCommentDto>> GetCommentsAsync(Guid documentId, CancellationToken ct)
    {
        var exists = await db.Documents.AnyAsync(d => d.Id == documentId, ct);
        if (!exists)
        {
            throw new ResourceNotFoundException($"Không tìm thấy tài liệu với Id '{documentId}'.");
        }

        var comments = await db.DocumentComments
            .AsNoTracking()
            .Where(c => c.DocumentId == documentId)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);

        return comments.Select(MapComment).ToList();
    }

    public async Task<DocumentCommentDto> AddCommentAsync(
        Guid documentId,
        CreateCommentRequest request,
        string correlationId,
        CancellationToken ct)
    {
        var doc = await FindDocumentForWriteAsync(documentId, ct);

        if (string.IsNullOrWhiteSpace(request.Author))
        {
            throw new BusinessValidationException("Tên người bình luận (Author) không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(request.Content))
        {
            throw new BusinessValidationException("Nội dung bình luận không được để trống.");
        }

        var now = DateTimeOffset.UtcNow;
        var author = request.Author.Trim();
        var content = request.Content.Trim();

        var comment = new DocumentCommentEntity
        {
            CommentId = Guid.NewGuid(),
            DocumentId = doc.Id,
            Author = author,
            Content = content,
            CreatedAt = now
        };

        db.DocumentComments.Add(comment);
        doc.UpdatedAt = now;

        AddHistoryAndOutbox(
            doc,
            action: "CommentAdded",
            fromStatus: doc.Status,
            toStatus: doc.Status,
            performedBy: author,
            note: content.Length > 200 ? content[..200] + "..." : content,
            routingKey: EventBusConstants.RoutingKeys.Commented,
            eventType: "DocumentCommented",
            correlationId: correlationId,
            idempotencyKey: null,
            timestamp: now);

        await SaveChangesWithConcurrencyAsync(ct);
        return MapComment(comment);
    }

    public async Task<DocumentAttachmentDto> AddAttachmentAsync(
        Guid documentId,
        IFormFile file,
        string uploadedBy,
        CancellationToken ct)
    {
        var doc = await FindDocumentForWriteAsync(documentId, ct);
        var saved = await fileStorage.SaveAsync(file, ct);
        var now = DateTimeOffset.UtcNow;
        var actor = string.IsNullOrWhiteSpace(uploadedBy) ? doc.Creator : uploadedBy.Trim();

        var attachment = new DocumentAttachmentEntity
        {
            AttachmentId = Guid.NewGuid(),
            DocumentId = doc.Id,
            FileName = saved.SafeOriginalName,
            StoredFileName = saved.StoredFileName,
            ContentType = saved.ContentType,
            FileSizeBytes = saved.Size,
            UploadedBy = actor,
            UploadedAt = now
        };

        db.DocumentAttachments.Add(attachment);
        db.DocumentHistories.Add(new DocumentHistoryEntity
        {
            HistoryId = Guid.NewGuid(),
            DocumentId = doc.Id,
            Action = "AttachmentAdded",
            FromStatus = doc.Status,
            ToStatus = doc.Status,
            PerformedBy = actor,
            Note = $"Đính kèm tệp '{saved.SafeOriginalName}' ({saved.Size:N0} bytes).",
            Timestamp = now,
            VersionAfter = doc.Version
        });

        await SaveChangesWithConcurrencyAsync(ct);
        return MapAttachment(attachment);
    }

    public async Task<(Stream Stream, string FileName, string ContentType)> DownloadAttachmentAsync(
        Guid documentId,
        Guid attachmentId,
        CancellationToken ct)
    {
        var attachment = await db.DocumentAttachments
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.DocumentId == documentId && a.AttachmentId == attachmentId, ct)
            ?? throw new ResourceNotFoundException($"Không tìm thấy tệp đính kèm '{attachmentId}'.");

        var stream = fileStorage.OpenRead(attachment.StoredFileName);
        return (stream, attachment.FileName, attachment.ContentType);
    }

    public async Task DeleteAttachmentAsync(
        Guid documentId,
        Guid attachmentId,
        string performedBy,
        CancellationToken ct)
    {
        var doc = await FindDocumentForWriteAsync(documentId, ct);
        if (doc.Status != DocumentStatus.Draft)
        {
            throw new BusinessValidationException("Chỉ được phép xóa tệp đính kèm khi tài liệu ở trạng thái Draft.");
        }

        var attachment = await db.DocumentAttachments
            .FirstOrDefaultAsync(a => a.DocumentId == documentId && a.AttachmentId == attachmentId, ct)
            ?? throw new ResourceNotFoundException($"Không tìm thấy tệp đính kèm '{attachmentId}'.");

        db.DocumentAttachments.Remove(attachment);
        await SaveChangesWithConcurrencyAsync(ct);

        fileStorage.DeleteIfExists(attachment.StoredFileName);
    }

    public async Task<DocumentStatsDto> GetStatsAsync(CancellationToken ct)
    {
        var docs = await db.Documents.AsNoTracking().ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;

        var approvedDurations = docs
            .Where(d => d.Status == DocumentStatus.Approved && d.SubmittedAt.HasValue && d.CompletedAt.HasValue)
            .Select(d => (d.CompletedAt!.Value - d.SubmittedAt!.Value).TotalMinutes)
            .Where(m => m >= 0)
            .ToList();

        var avgMinutes = approvedDurations.Count > 0
            ? Math.Round(approvedDurations.Average(), 1)
            : 0;

        var byPriority = Enum.GetValues<DocumentPriority>()
            .ToDictionary(p => p.ToString(), p => docs.Count(d => d.Priority == p));

        var workloads = docs
            .GroupBy(d => d.Approver)
            .Select(g => new ApproverWorkloadDto(
                g.Key,
                g.Count(d => d.Status == DocumentStatus.Submitted),
                g.Count(d => d.Status == DocumentStatus.Approved),
                g.Count(d => d.Status == DocumentStatus.Rejected)))
            .OrderByDescending(w => w.PendingCount)
            .ThenBy(w => w.Approver)
            .ToList();

        return new DocumentStatsDto(
            TotalCount: docs.Count,
            DraftCount: docs.Count(d => d.Status == DocumentStatus.Draft),
            SubmittedCount: docs.Count(d => d.Status == DocumentStatus.Submitted),
            ApprovedCount: docs.Count(d => d.Status == DocumentStatus.Approved),
            RejectedCount: docs.Count(d => d.Status == DocumentStatus.Rejected),
            CancelledCount: docs.Count(d => d.Status == DocumentStatus.Cancelled),
            OverdueCount: docs.Count(d => d.Status == DocumentStatus.Submitted && d.DueDate.HasValue && d.DueDate.Value < now),
            UrgentCount: docs.Count(d => d.Priority == DocumentPriority.Urgent && d.Status != DocumentStatus.Approved && d.Status != DocumentStatus.Cancelled),
            AverageApprovalMinutes: avgMinutes,
            ByPriority: byPriority,
            ApproverWorkloads: workloads);
    }

    public async Task<byte[]> ExportCsvAsync(DocumentFilterQuery query, CancellationToken ct)
    {
        var docs = await BuildFilteredQuery(query)
            .OrderByDescending(d => d.UpdatedAt)
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("Id,Title,Category,Priority,Status,Creator,Approver,Version,DueDate,IsOverdue,CreatedAt,UpdatedAt");

        var now = DateTimeOffset.UtcNow;
        foreach (var d in docs)
        {
            var isOverdue = d.Status == DocumentStatus.Submitted && d.DueDate.HasValue && d.DueDate.Value < now;
            sb.AppendLine(string.Join(",",
                CsvEscape(d.Id.ToString()),
                CsvEscape(d.Title),
                CsvEscape(d.Category),
                CsvEscape(d.Priority.ToString()),
                CsvEscape(d.Status.ToString()),
                CsvEscape(d.Creator),
                CsvEscape(d.Approver),
                d.Version.ToString(CultureInfo.InvariantCulture),
                CsvEscape(d.DueDate?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty),
                isOverdue ? "Yes" : "No",
                CsvEscape(d.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                CsvEscape(d.UpdatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))));
        }

        var utf8Bom = new byte[] { 0xEF, 0xBB, 0xBF };
        var csvBytes = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[utf8Bom.Length + csvBytes.Length];
        Buffer.BlockCopy(utf8Bom, 0, result, 0, utf8Bom.Length);
        Buffer.BlockCopy(csvBytes, 0, result, utf8Bom.Length, csvBytes.Length);
        return result;
    }

    public async Task<IReadOnlyList<OutboxMessageDto>> GetOutboxAsync(int take, CancellationToken ct)
    {
        var limit = Math.Clamp(take, 1, 200);
        var items = await db.OutboxMessages
            .AsNoTracking()
            .OrderByDescending(o => o.OccurredAt)
            .Take(limit)
            .ToListAsync(ct);

        return items.Select(MapOutbox).ToList();
    }

    public async Task<OutboxMessageDto> RetryOutboxAsync(Guid outboxId, CancellationToken ct)
    {
        var msg = await db.OutboxMessages.FirstOrDefaultAsync(o => o.Id == outboxId, ct)
            ?? throw new ResourceNotFoundException($"Không tìm thấy Outbox message '{outboxId}'.");

        msg.Status = OutboxStatus.Pending;
        msg.NextAttemptAt = DateTimeOffset.UtcNow;
        msg.LastError = null;
        await db.SaveChangesAsync(ct);

        return MapOutbox(msg);
    }

    public async Task SeedSampleDataAsync(CancellationToken ct)
    {
        if (await db.Documents.IgnoreQueryFilters().AnyAsync(ct))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var docs = new List<DocumentEntity>
        {
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Tờ trình mua sắm cụm máy chủ RabbitMQ & Backup 2026",
                Content = "Đề xuất đầu tư 02 máy chủ dự phòng phục vụ hệ thống phân tán và lưu trữ dữ liệu SQLite/Outbox.",
                Category = "Kỹ thuật",
                Priority = DocumentPriority.Urgent,
                Tags = "ha-tang,rabbitmq,server",
                Creator = "nguyen.kim.thanh.long",
                Approver = "truong.phong.hc",
                Status = DocumentStatus.Submitted,
                DueDate = now.AddHours(-6), // Quá hạn để demo badge Overdue
                Version = 2,
                CreatedAt = now.AddDays(-2),
                UpdatedAt = now.AddHours(-12),
                SubmittedAt = now.AddHours(-12)
            },
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Đề nghị thanh toán chi phí bản quyền phần mềm Q4",
                Content = "Tổng hợp hóa đơn gia hạn JetBrains, Visual Studio Enterprise và chứng chỉ SSL.",
                Category = "Tài chính",
                Priority = DocumentPriority.High,
                Tags = "thanh-toan,tai-chinh,q4",
                Creator = "nguyen.kim.thanh.long",
                Approver = "ke.toan.truong",
                Status = DocumentStatus.Submitted,
                DueDate = now.AddDays(2),
                Version = 2,
                CreatedAt = now.AddDays(-1),
                UpdatedAt = now.AddHours(-3),
                SubmittedAt = now.AddHours(-3)
            },
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Quy trình vận hành chuẩn (SOP) xử lý sự cố Dead Letter Queue",
                Content = "Hướng dẫn kiểm tra document.notifications.dlq, phân tích header x-retry-count và replay thông báo.",
                Category = "Kỹ thuật",
                Priority = DocumentPriority.Normal,
                Tags = "sop,dlq,devops",
                Creator = "nguyen.kim.thanh.long",
                Approver = "truong.phong.hc",
                Status = DocumentStatus.Approved,
                DueDate = now.AddDays(1),
                Version = 3,
                CreatedAt = now.AddDays(-4),
                UpdatedAt = now.AddDays(-1),
                SubmittedAt = now.AddDays(-2),
                CompletedAt = now.AddDays(-1)
            },
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Kế hoạch tuyển dụng thực tập sinh .NET Distributed Systems",
                Content = "Đề xuất tuyển 04 thực tập sinh chuyên ngành Kỹ thuật Phần mềm tham gia dự án DT12.",
                Category = "Nhân sự",
                Priority = DocumentPriority.Normal,
                Tags = "tuyen-dung,intern,dotnet",
                Creator = "nguyen.kim.thanh.long",
                Approver = "ban.giam.doc",
                Status = DocumentStatus.Rejected,
                RejectionReason = "Cần bổ sung ngân sách đào tạo và lộ trình đánh giá sau 2 tháng.",
                DueDate = now.AddDays(3),
                Version = 2,
                CreatedAt = now.AddDays(-3),
                UpdatedAt = now.AddHours(-18),
                SubmittedAt = now.AddDays(-1),
                CompletedAt = now.AddHours(-18)
            },
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Dự thảo nội quy làm việc Hybrid năm 2027",
                Content = "Bản nháp quy định lịch làm việc linh hoạt và cơ chế check-in trực tuyến.",
                Category = "Hành chính",
                Priority = DocumentPriority.Low,
                Tags = "noi-quy,hybrid",
                Creator = "nguyen.kim.thanh.long",
                Approver = "truong.phong.hc",
                Status = DocumentStatus.Draft,
                DueDate = now.AddDays(7),
                Version = 1,
                CreatedAt = now.AddHours(-5),
                UpdatedAt = now.AddHours(-5)
            },
            new()
            {
                Id = Guid.NewGuid(),
                Title = "Đề xuất tổ chức hội thảo nội bộ cũ (đã thay thế)",
                Content = "Tài liệu cũ đã được hủy do gộp vào kế hoạch đào tạo quý mới.",
                Category = "Hành chính",
                Priority = DocumentPriority.Low,
                Tags = "hoi-thao,archived",
                Creator = "nguyen.kim.thanh.long",
                Approver = "truong.phong.hc",
                Status = DocumentStatus.Cancelled,
                Version = 2,
                CreatedAt = now.AddDays(-5),
                UpdatedAt = now.AddDays(-3),
                CompletedAt = now.AddDays(-3)
            }
        };

        db.Documents.AddRange(docs);

        foreach (var d in docs)
        {
            db.DocumentHistories.Add(new DocumentHistoryEntity
            {
                HistoryId = Guid.NewGuid(),
                DocumentId = d.Id,
                Action = "Created",
                FromStatus = null,
                ToStatus = DocumentStatus.Draft,
                PerformedBy = d.Creator,
                Note = "Khởi tạo tài liệu mẫu.",
                Timestamp = d.CreatedAt,
                VersionAfter = 1
            });

            if (d.Status != DocumentStatus.Draft)
            {
                db.DocumentHistories.Add(new DocumentHistoryEntity
                {
                    HistoryId = Guid.NewGuid(),
                    DocumentId = d.Id,
                    Action = d.Status == DocumentStatus.Cancelled ? "Cancelled" : "Submitted",
                    FromStatus = DocumentStatus.Draft,
                    ToStatus = d.Status == DocumentStatus.Cancelled ? DocumentStatus.Cancelled : DocumentStatus.Submitted,
                    PerformedBy = d.Creator,
                    Note = d.Status == DocumentStatus.Cancelled ? "Hủy tài liệu mẫu." : "Gửi duyệt tài liệu.",
                    Timestamp = d.SubmittedAt ?? d.UpdatedAt,
                    VersionAfter = 2
                });
            }

            if (d.Status is DocumentStatus.Approved or DocumentStatus.Rejected)
            {
                db.DocumentHistories.Add(new DocumentHistoryEntity
                {
                    HistoryId = Guid.NewGuid(),
                    DocumentId = d.Id,
                    Action = d.Status == DocumentStatus.Approved ? "Approved" : "Rejected",
                    FromStatus = DocumentStatus.Submitted,
                    ToStatus = d.Status,
                    PerformedBy = d.Approver,
                    Note = d.Status == DocumentStatus.Approved
                        ? "Đã kiểm tra và phê duyệt."
                        : d.RejectionReason ?? "Từ chối.",
                    Timestamp = d.CompletedAt ?? d.UpdatedAt,
                    VersionAfter = d.Version
                });
            }
        }

        // Seed 1 comment on first document
        db.DocumentComments.Add(new DocumentCommentEntity
        {
            CommentId = Guid.NewGuid(),
            DocumentId = docs[0].Id,
            Author = "truong.phong.hc",
            Content = "Đã nhận hồ sơ, đang rà soát bảng báo giá từ nhà cung cấp.",
            CreatedAt = now.AddHours(-4)
        });

        await db.SaveChangesAsync(ct);
    }

    private async Task<DocumentDto> TransitionAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        DocumentStatus[] allowedFrom,
        DocumentStatus targetStatus,
        string action,
        string routingKey,
        string eventType,
        Func<DocumentEntity, string> defaultActorSelector,
        string defaultNote,
        bool requireNote,
        bool checkSelfApproval,
        CancellationToken ct)
    {
        var doc = await FindDocumentForWriteAsync(id, ct);

        EnsureExpectedVersion(doc, request.ExpectedVersion ?? ifMatchVersion);

        if (!allowedFrom.Contains(doc.Status))
        {
            throw new BusinessValidationException(
                $"Không thể chuyển trạng thái từ '{doc.Status}' sang '{targetStatus}'. Trạng thái hợp lệ: {string.Join(", ", allowedFrom)}.");
        }

        var actor = FirstNonEmpty(request.PerformedBy) ?? defaultActorSelector(doc);
        if (checkSelfApproval && PreventSelfApproval &&
            string.Equals(actor, doc.Creator, StringComparison.OrdinalIgnoreCase))
        {
            throw new ForbiddenOperationException(
                $"Vi phạm phân tách nhiệm vụ (Separation of Duties): người tạo '{doc.Creator}' không được tự phê duyệt hoặc từ chối tài liệu của chính mình.");
        }

        var note = FirstNonEmpty(request.Note, request.Reason) ?? defaultNote;
        if (requireNote && string.IsNullOrWhiteSpace(note))
        {
            throw new BusinessValidationException("Bắt buộc phải nhập lý do (note hoặc reason) khi từ chối tài liệu.");
        }

        var previousStatus = doc.Status;
        var now = DateTimeOffset.UtcNow;

        doc.Status = targetStatus;
        doc.Version += 1;
        doc.UpdatedAt = now;

        if (targetStatus == DocumentStatus.Submitted)
        {
            doc.SubmittedAt = now;
            doc.CompletedAt = null;
        }
        else if (targetStatus is DocumentStatus.Approved or DocumentStatus.Rejected or DocumentStatus.Cancelled)
        {
            doc.CompletedAt = now;
        }
        else if (targetStatus == DocumentStatus.Draft)
        {
            doc.CompletedAt = null;
        }

        if (targetStatus == DocumentStatus.Rejected)
        {
            doc.RejectionReason = note;
        }

        var effectiveKey = FirstNonEmpty(idempotencyKey, request.IdempotencyKey);

        AddHistoryAndOutbox(
            doc,
            action: action,
            fromStatus: previousStatus,
            toStatus: targetStatus,
            performedBy: actor,
            note: note,
            routingKey: routingKey,
            eventType: eventType,
            correlationId: correlationId,
            idempotencyKey: effectiveKey,
            timestamp: now);

        await SaveChangesWithConcurrencyAsync(ct);
        return MapToDto(doc);
    }

    private void AddHistoryAndOutbox(
        DocumentEntity doc,
        string action,
        DocumentStatus? fromStatus,
        DocumentStatus toStatus,
        string performedBy,
        string note,
        string routingKey,
        string eventType,
        string correlationId,
        string? idempotencyKey,
        DateTimeOffset timestamp)
    {
        db.DocumentHistories.Add(new DocumentHistoryEntity
        {
            HistoryId = Guid.NewGuid(),
            DocumentId = doc.Id,
            Action = action,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            PerformedBy = performedBy,
            Note = note,
            Timestamp = timestamp,
            VersionAfter = doc.Version,
            IdempotencyKey = idempotencyKey
        });

        var eventId = Guid.NewGuid();
        var domainEvent = new DocumentDomainEvent(
            EventId: eventId,
            EventType: eventType,
            DocumentId: doc.Id,
            Title: doc.Title,
            FromStatus: fromStatus,
            ToStatus: toStatus,
            Creator: doc.Creator,
            Approver: doc.Approver,
            PerformedBy: performedBy,
            Note: note,
            Version: doc.Version,
            Priority: doc.Priority,
            OccurredAt: timestamp,
            CorrelationId: correlationId);

        db.OutboxMessages.Add(new OutboxMessageEntity
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            EventType = eventType,
            RoutingKey = routingKey,
            PayloadJson = JsonSerializer.Serialize(domainEvent, JsonOptions),
            CorrelationId = correlationId,
            OccurredAt = timestamp,
            Status = OutboxStatus.Pending,
            RetryCount = 0
        });
    }

    private IQueryable<DocumentEntity> BuildFilteredQuery(DocumentFilterQuery query)
    {
        var q = db.Documents.AsNoTracking().AsQueryable();

        if (query.Status.HasValue)
        {
            q = q.Where(d => d.Status == query.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Creator))
        {
            var creator = query.Creator.Trim().ToLowerInvariant();
            q = q.Where(d => d.Creator.ToLower() == creator);
        }

        if (!string.IsNullOrWhiteSpace(query.Approver))
        {
            var approver = query.Approver.Trim().ToLowerInvariant();
            q = q.Where(d => d.Approver.ToLower() == approver);
        }

        if (query.Priority.HasValue)
        {
            q = q.Where(d => d.Priority == query.Priority.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            var cat = query.Category.Trim().ToLowerInvariant();
            q = q.Where(d => d.Category.ToLower() == cat);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            q = q.Where(d =>
                d.Title.ToLower().Contains(term) ||
                d.Content.ToLower().Contains(term) ||
                d.Tags.ToLower().Contains(term) ||
                d.Creator.ToLower().Contains(term) ||
                d.Approver.ToLower().Contains(term));
        }

        if (query.OverdueOnly)
        {
            var now = DateTimeOffset.UtcNow;
            q = q.Where(d => d.Status == DocumentStatus.Submitted && d.DueDate != null && d.DueDate < now);
        }

        return q;
    }

    private async Task<DocumentEntity> FindDocumentForWriteAsync(Guid id, CancellationToken ct) =>
        await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct)
        ?? throw new ResourceNotFoundException($"Không tìm thấy tài liệu với Id '{id}'.");

    private static void EnsureExpectedVersion(DocumentEntity doc, int? expectedVersion)
    {
        if (expectedVersion.HasValue && expectedVersion.Value != doc.Version)
        {
            throw new ConcurrencyConflictException(
                $"Xung đột phiên bản (Optimistic Concurrency): tài liệu đã thay đổi.",
                $"Version hiện tại: {doc.Version}, Version yêu cầu: {expectedVersion.Value}. Vui lòng tải lại dữ liệu mới nhất.");
        }
    }

    private async Task SaveChangesWithConcurrencyAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(
                "Xung đột dữ liệu đồng thời (Optimistic Concurrency): tài liệu vừa được cập nhật bởi phiên làm việc khác.",
                ex.Message);
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                return v.Trim();
            }
        }
        return null;
    }

    private static string CsvEscape(string value)
    {
        var escaped = value.Replace("\"", "\"\"");
        return $"\"{escaped}\"";
    }

    private static DocumentDto MapToDto(DocumentEntity d)
    {
        var isOverdue = d.Status == DocumentStatus.Submitted
            && d.DueDate.HasValue
            && d.DueDate.Value < DateTimeOffset.UtcNow;

        return new DocumentDto(
            d.Id,
            d.Title,
            d.Content,
            d.Category,
            d.Priority,
            d.Tags,
            d.Creator,
            d.Creator,
            d.Approver,
            d.Status,
            d.DueDate,
            isOverdue,
            d.RejectionReason,
            d.Version,
            d.CreatedAt,
            d.UpdatedAt,
            d.SubmittedAt,
            d.CompletedAt);
    }

    private static DocumentHistoryDto MapHistory(DocumentHistoryEntity h) => new(
        h.HistoryId,
        h.DocumentId,
        h.Action,
        h.FromStatus,
        h.ToStatus,
        h.PerformedBy,
        h.Note,
        h.Timestamp,
        h.VersionAfter,
        h.IdempotencyKey);

    private static DocumentCommentDto MapComment(DocumentCommentEntity c) => new(
        c.CommentId,
        c.DocumentId,
        c.Author,
        c.Content,
        c.CreatedAt);

    private static DocumentAttachmentDto MapAttachment(DocumentAttachmentEntity a) => new(
        a.AttachmentId,
        a.DocumentId,
        a.FileName,
        a.ContentType,
        a.FileSizeBytes,
        a.UploadedBy,
        a.UploadedAt);

    private static OutboxMessageDto MapOutbox(OutboxMessageEntity o) => new(
        o.Id,
        o.EventId,
        o.EventType,
        o.RoutingKey,
        o.CorrelationId,
        o.Status,
        o.RetryCount,
        o.OccurredAt,
        o.NextAttemptAt,
        o.ProcessedAt,
        o.LastError);
}
