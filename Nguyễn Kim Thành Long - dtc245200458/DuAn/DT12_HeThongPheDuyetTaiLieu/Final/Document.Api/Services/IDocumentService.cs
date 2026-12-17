using Document.Contracts;
using Document.Contracts.Dtos;

namespace Document.Api.Services;

public sealed record DocumentFilterQuery(
    DocumentStatus? Status = null,
    string? Creator = null,
    string? Approver = null,
    DocumentPriority? Priority = null,
    string? Category = null,
    string? Search = null,
    bool OverdueOnly = false,
    int Page = 1,
    int PageSize = 20,
    string SortBy = "updatedAt",
    string SortDir = "desc");

public interface IDocumentService
{
    Task<(DocumentDto Document, bool CreatedNew)> CreateAsync(
        CreateDocumentRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct);

    Task<PagedResult<DocumentDto>> QueryAsync(DocumentFilterQuery query, CancellationToken ct);

    Task<DocumentDetailDto> GetByIdAsync(Guid id, CancellationToken ct);

    Task<DocumentDto> UpdateAsync(
        Guid id,
        UpdateDocumentRequest request,
        int? ifMatchVersion,
        CancellationToken ct);

    Task DeleteAsync(Guid id, string? performedBy, int? expectedVersion, CancellationToken ct);

    Task<DocumentDto> SubmitAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct);

    Task<DocumentDto> ApproveAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct);

    Task<DocumentDto> RejectAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct);

    Task<DocumentDto> ReviseAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct);

    Task<DocumentDto> CancelAsync(
        Guid id,
        TransitionDocumentRequest request,
        int? ifMatchVersion,
        string? idempotencyKey,
        string correlationId,
        CancellationToken ct);

    Task<IReadOnlyList<DocumentCommentDto>> GetCommentsAsync(Guid documentId, CancellationToken ct);

    Task<DocumentCommentDto> AddCommentAsync(
        Guid documentId,
        CreateCommentRequest request,
        string correlationId,
        CancellationToken ct);

    Task<DocumentAttachmentDto> AddAttachmentAsync(
        Guid documentId,
        IFormFile file,
        string uploadedBy,
        CancellationToken ct);

    Task<(Stream Stream, string FileName, string ContentType)> DownloadAttachmentAsync(
        Guid documentId,
        Guid attachmentId,
        CancellationToken ct);

    Task DeleteAttachmentAsync(
        Guid documentId,
        Guid attachmentId,
        string performedBy,
        CancellationToken ct);

    Task<DocumentStatsDto> GetStatsAsync(CancellationToken ct);

    Task<byte[]> ExportCsvAsync(DocumentFilterQuery query, CancellationToken ct);

    Task<IReadOnlyList<OutboxMessageDto>> GetOutboxAsync(int take, CancellationToken ct);

    Task<OutboxMessageDto> RetryOutboxAsync(Guid outboxId, CancellationToken ct);

    Task SeedSampleDataAsync(CancellationToken ct);
}
