using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Api.Data;
using Document.Api.Hubs;
using Document.Api.Services;
using Document.Contracts;
using Document.Contracts.Dtos;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new JsonStringEnumConverter() }
};

builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

var dbPath = Path.Combine(builder.Environment.ContentRootPath, "document_approval.db");
builder.Services.AddDbContext<DocumentDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

builder.Services.AddSingleton<FileStorageService>();
builder.Services.AddSingleton<RabbitMqConnectionProvider>();
builder.Services.AddScoped<IDocumentService, DocumentService>();
builder.Services.AddScoped<NotificationProxyService>();
builder.Services.AddHostedService<OutboxPublisherWorker>();

builder.Services.AddHttpClient("NotificationService", client =>
{
    var baseUrl = builder.Configuration["NotificationService:BaseUrl"] ?? "http://localhost:5002";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(5);
});

var app = builder.Build();

await InitializeDatabaseAsync(app.Services);

// Global Exception Handler -> luôn trả JSON thống nhất { error, code, detail, traceId }
app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var exception = feature?.Error;
        var traceId = context.TraceIdentifier;

        var (statusCode, code, message, detail) = exception switch
        {
            BusinessValidationException ex => (StatusCodes.Status400BadRequest, ex.Code, ex.Message, ex.Detail),
            ForbiddenOperationException ex => (StatusCodes.Status403Forbidden, ex.Code, ex.Message, ex.Detail),
            ResourceNotFoundException ex => (StatusCodes.Status404NotFound, ex.Code, ex.Message, ex.Detail),
            ConcurrencyConflictException ex => (StatusCodes.Status409Conflict, ex.Code, ex.Message, ex.Detail),
            ServiceUnavailableException ex => (StatusCodes.Status503ServiceUnavailable, ex.Code, ex.Message, ex.Detail),
            BadHttpRequestException ex => (StatusCodes.Status400BadRequest, "BAD_REQUEST", "Dữ liệu gửi lên không đúng định dạng JSON hợp lệ.", ex.Message),
            _ => (StatusCodes.Status500InternalServerError, "INTERNAL_ERROR", "Đã xảy ra lỗi hệ thống không mong muốn.", exception?.Message)
        };

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";

        var payload = new ApiErrorResponse(message, code, detail, traceId);
        await context.Response.WriteAsync(JsonSerializer.Serialize(payload, jsonOptions));
    });
});

app.MapOpenApi();
app.MapScalarApiReference(options =>
{
    options.Title = "DT12 – Document Approval Distributed API";
});
app.MapGet("/swagger", () => Results.Redirect("/scalar/v1")).ExcludeFromDescription();

app.UseDefaultFiles();
app.UseStaticFiles();

// 1. POST /documents
app.MapPost("/documents", async (
    CreateDocumentRequest request,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var idempotencyKey = httpRequest.Headers["Idempotency-Key"].FirstOrDefault();
    var correlationId = GetCorrelationId(httpRequest);
    var (doc, createdNew) = await service.CreateAsync(request, idempotencyKey, correlationId, ct);

    return createdNew
        ? Results.Created($"/documents/{doc.Id}", doc)
        : Results.Ok(doc);
})
.WithName("CreateDocument");

// 2. GET /documents
app.MapGet("/documents", async (
    string? status,
    string? creator,
    string? approver,
    string? priority,
    string? category,
    string? search,
    bool? overdueOnly,
    int? page,
    int? pageSize,
    string? sortBy,
    string? sortDir,
    IDocumentService service,
    CancellationToken ct) =>
{
    var filter = ParseFilterQuery(status, creator, approver, priority, category, search, overdueOnly, page, pageSize, sortBy, sortDir);
    var result = await service.QueryAsync(filter, ct);
    return Results.Ok(result);
})
.WithName("GetDocuments");

// 15. GET /documents/stats
app.MapGet("/documents/stats", async (IDocumentService service, CancellationToken ct) =>
    Results.Ok(await service.GetStatsAsync(ct)))
.WithName("GetDocumentStats");

// 16. GET /documents/export/csv
app.MapGet("/documents/export/csv", async (
    string? status,
    string? creator,
    string? approver,
    string? priority,
    string? category,
    string? search,
    bool? overdueOnly,
    IDocumentService service,
    CancellationToken ct) =>
{
    var filter = ParseFilterQuery(status, creator, approver, priority, category, search, overdueOnly, 1, 1000, "updatedAt", "desc");
    var bytes = await service.ExportCsvAsync(filter, ct);
    var fileName = $"documents-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
    return Results.File(bytes, "text/csv; charset=utf-8", fileName);
})
.WithName("ExportDocumentsCsv");

// 3. GET /documents/{id}
app.MapGet("/documents/{id:guid}", async (Guid id, IDocumentService service, CancellationToken ct) =>
    Results.Ok(await service.GetByIdAsync(id, ct)))
.WithName("GetDocumentById");

// 7. PUT /documents/{id}
app.MapPut("/documents/{id:guid}", async (
    Guid id,
    UpdateDocumentRequest request,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var ifMatch = ParseIfMatchVersion(httpRequest);
    var updated = await service.UpdateAsync(id, request, ifMatch, ct);
    return Results.Ok(updated);
})
.WithName("UpdateDocument");

// 8. DELETE /documents/{id}
app.MapDelete("/documents/{id:guid}", async (
    Guid id,
    int? expectedVersion,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var actor = httpRequest.Headers["X-User"].FirstOrDefault();
    var ifMatch = expectedVersion ?? ParseIfMatchVersion(httpRequest);
    await service.DeleteAsync(id, actor, ifMatch, ct);
    return Results.NoContent();
})
.WithName("DeleteDocument");

// 4. POST /documents/{id}/submit
app.MapPost("/documents/{id:guid}/submit", async (
    Guid id,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var req = await ReadTransitionRequestAsync(httpRequest, jsonOptions, ct);
    var doc = await service.SubmitAsync(
        id, req, ParseIfMatchVersion(httpRequest),
        httpRequest.Headers["Idempotency-Key"].FirstOrDefault(),
        GetCorrelationId(httpRequest), ct);
    return Results.Ok(doc);
})
.WithName("SubmitDocument");

// 5. POST /documents/{id}/approve
app.MapPost("/documents/{id:guid}/approve", async (
    Guid id,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var req = await ReadTransitionRequestAsync(httpRequest, jsonOptions, ct);
    var doc = await service.ApproveAsync(
        id, req, ParseIfMatchVersion(httpRequest),
        httpRequest.Headers["Idempotency-Key"].FirstOrDefault(),
        GetCorrelationId(httpRequest), ct);
    return Results.Ok(doc);
})
.WithName("ApproveDocument");

// 6. POST /documents/{id}/reject
app.MapPost("/documents/{id:guid}/reject", async (
    Guid id,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var req = await ReadTransitionRequestAsync(httpRequest, jsonOptions, ct);
    var doc = await service.RejectAsync(
        id, req, ParseIfMatchVersion(httpRequest),
        httpRequest.Headers["Idempotency-Key"].FirstOrDefault(),
        GetCorrelationId(httpRequest), ct);
    return Results.Ok(doc);
})
.WithName("RejectDocument");

// 9. POST /documents/{id}/revise
app.MapPost("/documents/{id:guid}/revise", async (
    Guid id,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var req = await ReadTransitionRequestAsync(httpRequest, jsonOptions, ct);
    var doc = await service.ReviseAsync(
        id, req, ParseIfMatchVersion(httpRequest),
        httpRequest.Headers["Idempotency-Key"].FirstOrDefault(),
        GetCorrelationId(httpRequest), ct);
    return Results.Ok(doc);
})
.WithName("ReviseDocument");

// 10. POST /documents/{id}/cancel
app.MapPost("/documents/{id:guid}/cancel", async (
    Guid id,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var req = await ReadTransitionRequestAsync(httpRequest, jsonOptions, ct);
    var doc = await service.CancelAsync(
        id, req, ParseIfMatchVersion(httpRequest),
        httpRequest.Headers["Idempotency-Key"].FirstOrDefault(),
        GetCorrelationId(httpRequest), ct);
    return Results.Ok(doc);
})
.WithName("CancelDocument");

// 11. POST /documents/{id}/attachments
app.MapPost("/documents/{id:guid}/attachments", async (
    Guid id,
    IFormFile file,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var uploadedBy = httpRequest.Headers["X-User"].FirstOrDefault()
        ?? httpRequest.Form["uploadedBy"].FirstOrDefault()
        ?? "nguyen.kim.thanh.long";

    var dto = await service.AddAttachmentAsync(id, file, uploadedBy, ct);
    return Results.Created($"/documents/{id}/attachments/{dto.AttachmentId}/download", dto);
})
.DisableAntiforgery()
.WithName("UploadAttachment");

// 12. GET /documents/{id}/attachments/{attachmentId}/download
app.MapGet("/documents/{id:guid}/attachments/{attachmentId:guid}/download", async (
    Guid id,
    Guid attachmentId,
    IDocumentService service,
    CancellationToken ct) =>
{
    var (stream, fileName, contentType) = await service.DownloadAttachmentAsync(id, attachmentId, ct);
    return Results.File(stream, contentType, fileName);
})
.WithName("DownloadAttachment");

// 13. DELETE /documents/{id}/attachments/{attachmentId}
app.MapDelete("/documents/{id:guid}/attachments/{attachmentId:guid}", async (
    Guid id,
    Guid attachmentId,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var actor = httpRequest.Headers["X-User"].FirstOrDefault() ?? "nguyen.kim.thanh.long";
    await service.DeleteAttachmentAsync(id, attachmentId, actor, ct);
    return Results.NoContent();
})
.WithName("DeleteAttachment");

// 14. GET & POST /documents/{id}/comments
app.MapGet("/documents/{id:guid}/comments", async (
    Guid id,
    IDocumentService service,
    CancellationToken ct) => Results.Ok(await service.GetCommentsAsync(id, ct)))
.WithName("GetComments");

app.MapPost("/documents/{id:guid}/comments", async (
    Guid id,
    CreateCommentRequest request,
    HttpRequest httpRequest,
    IDocumentService service,
    CancellationToken ct) =>
{
    var dto = await service.AddCommentAsync(id, request, GetCorrelationId(httpRequest), ct);
    return Results.Created($"/documents/{id}/comments", dto);
})
.WithName("AddComment");

// 17. GET /outbox & POST /outbox/{id}/retry
app.MapGet("/outbox", async (int? take, IDocumentService service, CancellationToken ct) =>
    Results.Ok(await service.GetOutboxAsync(take ?? 50, ct)))
.WithName("GetOutboxMessages");

app.MapPost("/outbox/{id:guid}/retry", async (Guid id, IDocumentService service, CancellationToken ct) =>
    Results.Ok(await service.RetryOutboxAsync(id, ct)))
.WithName("RetryOutboxMessage");

// 18. Proxy Notification APIs (cùng origin 5001)
app.MapGet("/api/notifications", async (
    string? recipient,
    bool? unreadOnly,
    int? page,
    int? pageSize,
    NotificationProxyService proxy,
    CancellationToken ct) =>
    Results.Ok(await proxy.GetNotificationsAsync(recipient, unreadOnly ?? false, page ?? 1, pageSize ?? 30, ct)))
.WithName("ProxyGetNotifications");

app.MapGet("/api/notifications/unread-count", async (
    string? recipient,
    NotificationProxyService proxy,
    CancellationToken ct) =>
{
    var count = await proxy.GetUnreadCountAsync(recipient, ct);
    return Results.Ok(new { unreadCount = count });
})
.WithName("ProxyGetUnreadCount");

app.MapPost("/api/notifications/{id:guid}/read", async (
    Guid id,
    NotificationProxyService proxy,
    CancellationToken ct) =>
    Results.Ok(await proxy.MarkAsReadAsync(id, ct)))
.WithName("ProxyMarkNotificationRead");

app.MapPost("/api/notifications/mark-all-read", async (
    string? recipient,
    NotificationProxyService proxy,
    CancellationToken ct) =>
{
    var marked = await proxy.MarkAllAsReadAsync(recipient, ct);
    return Results.Ok(new { markedCount = marked });
})
.WithName("ProxyMarkAllNotificationsRead");

// 19. Internal SignalR Broadcast endpoint
app.MapPost("/internal/notifications/broadcast", async (
    BroadcastNotificationRequest request,
    HttpRequest httpRequest,
    IConfiguration config,
    IHubContext<NotificationHub> hubContext,
    CancellationToken ct) =>
{
    var expectedKey = config["NotificationService:InternalApiKey"] ?? "dt12-internal-secret-key";
    var providedKey = httpRequest.Headers["X-Internal-Key"].FirstOrDefault();

    if (!string.Equals(expectedKey, providedKey, StringComparison.Ordinal))
    {
        throw new ForbiddenOperationException("Khóa xác thực nội bộ (X-Internal-Key) không hợp lệ.");
    }

    foreach (var notification in request.Notifications)
    {
        await hubContext.Clients
            .Group(NotificationHub.NormalizeGroup(notification.Recipient))
            .SendAsync("ReceiveNotification", notification, ct);
    }

    await hubContext.Clients.All.SendAsync("NotificationsUpdated", request.Notifications.Count, ct);
    return Results.Ok(new { broadcasted = request.Notifications.Count });
})
.WithName("InternalBroadcastNotifications");

// 20. GET /health
app.MapGet("/health", async (
    DocumentDbContext db,
    RabbitMqConnectionProvider rabbitMq,
    NotificationProxyService notificationProxy,
    CancellationToken ct) =>
{
    var dbOk = await db.Database.CanConnectAsync(ct);
    var pendingOutbox = await db.OutboxMessages.CountAsync(o => o.Status == OutboxStatus.Pending, ct);
    var failedOutbox = await db.OutboxMessages.CountAsync(o => o.Status == OutboxStatus.Failed, ct);
    var rabbitOk = rabbitMq.IsConnected || await rabbitMq.TryEnsureConnectedAsync(ct);
    var notifHealth = await notificationProxy.CheckHealthAsync(ct);

    return Results.Ok(new
    {
        service = "Document.Api",
        status = dbOk ? "Healthy" : "Unhealthy",
        timestamp = DateTimeOffset.UtcNow,
        sqlite = new { connected = dbOk },
        rabbitMq = new { connected = rabbitOk, lastError = rabbitOk ? null : rabbitMq.LastError },
        outbox = new { pending = pendingOutbox, failed = failedOutbox },
        notificationService = new { online = notifHealth.Online, status = notifHealth.Status, detail = notifHealth.Detail }
    });
})
.WithName("HealthCheck");

app.MapHub<NotificationHub>("/hubs/notifications");

app.Run();

static async Task InitializeDatabaseAsync(IServiceProvider services)
{
    using var scope = services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<DocumentDbContext>();
    await db.Database.EnsureCreatedAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;");

    var docService = scope.ServiceProvider.GetRequiredService<IDocumentService>();
    await docService.SeedSampleDataAsync(CancellationToken.None);
}

static DocumentFilterQuery ParseFilterQuery(
    string? status,
    string? creator,
    string? approver,
    string? priority,
    string? category,
    string? search,
    bool? overdueOnly,
    int? page,
    int? pageSize,
    string? sortBy,
    string? sortDir)
{
    DocumentStatus? parsedStatus = null;
    if (!string.IsNullOrWhiteSpace(status))
    {
        if (!Enum.TryParse<DocumentStatus>(status.Trim(), ignoreCase: true, out var s) || !Enum.IsDefined(s))
        {
            throw new BusinessValidationException(
                $"Trạng thái '{status}' không hợp lệ. Các giá trị hỗ trợ: {string.Join(", ", Enum.GetNames<DocumentStatus>())}.");
        }
        parsedStatus = s;
    }

    DocumentPriority? parsedPriority = null;
    if (!string.IsNullOrWhiteSpace(priority))
    {
        if (!Enum.TryParse<DocumentPriority>(priority.Trim(), ignoreCase: true, out var p) || !Enum.IsDefined(p))
        {
            throw new BusinessValidationException(
                $"Mức ưu tiên '{priority}' không hợp lệ. Các giá trị hỗ trợ: {string.Join(", ", Enum.GetNames<DocumentPriority>())}.");
        }
        parsedPriority = p;
    }

    return new DocumentFilterQuery(
        Status: parsedStatus,
        Creator: creator,
        Approver: approver,
        Priority: parsedPriority,
        Category: category,
        Search: search,
        OverdueOnly: overdueOnly ?? false,
        Page: page ?? 1,
        PageSize: pageSize ?? 20,
        SortBy: sortBy ?? "updatedAt",
        SortDir: sortDir ?? "desc");
}

static int? ParseIfMatchVersion(HttpRequest request)
{
    var header = request.Headers.IfMatch.FirstOrDefault();
    if (string.IsNullOrWhiteSpace(header))
    {
        return null;
    }

    var cleaned = header.Trim().Trim('"').TrimStart('W', '/').Trim('"');
    return int.TryParse(cleaned, out var version) ? version : null;
}

static string GetCorrelationId(HttpRequest request)
{
    var cid = request.Headers["X-Correlation-Id"].FirstOrDefault();
    return string.IsNullOrWhiteSpace(cid) ? Guid.NewGuid().ToString("N") : cid.Trim();
}

static async Task<TransitionDocumentRequest> ReadTransitionRequestAsync(
    HttpRequest httpRequest,
    JsonSerializerOptions jsonOptions,
    CancellationToken ct)
{
    TransitionDocumentRequest? req = null;
    if (httpRequest.ContentLength is > 0 || httpRequest.Headers.TransferEncoding.Count > 0)
    {
        httpRequest.EnableBuffering();
        if (httpRequest.Body.CanRead)
        {
            req = await JsonSerializer.DeserializeAsync<TransitionDocumentRequest>(httpRequest.Body, jsonOptions, ct);
        }
    }

    req ??= new TransitionDocumentRequest();

    if (string.IsNullOrWhiteSpace(req.PerformedBy))
    {
        var headerUser = httpRequest.Headers["X-User"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(headerUser))
        {
            req = req with { PerformedBy = headerUser.Trim() };
        }
    }

    return req;
}
