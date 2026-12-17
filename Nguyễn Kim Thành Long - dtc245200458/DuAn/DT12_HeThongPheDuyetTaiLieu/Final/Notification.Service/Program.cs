using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Contracts.Dtos;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Notification.Service.Data;
using Notification.Service.Services;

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

var dbPath = Path.Combine(builder.Environment.ContentRootPath, "notifications.db");
builder.Services.AddDbContext<NotificationDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

builder.Services.AddScoped<NotificationStoreService>();
builder.Services.AddSingleton<SignalRForwarder>();
builder.Services.AddSingleton<RabbitMqNotificationConsumer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RabbitMqNotificationConsumer>());

builder.Services.AddHttpClient("DocumentApi", client =>
{
    var baseUrl = builder.Configuration["DocumentApi:BaseUrl"] ?? "http://localhost:5001";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(3);
});

var app = builder.Build();

await InitializeDatabaseAsync(app.Services);

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var exception = feature?.Error;
        var payload = new ApiErrorResponse(
            Error: "Đã xảy ra lỗi trong Notification.Service.",
            Code: "NOTIFICATION_ERROR",
            Detail: exception?.Message,
            TraceId: context.TraceIdentifier);

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(JsonSerializer.Serialize(payload, jsonOptions));
    });
});

app.MapOpenApi();

// 1. GET /notifications
app.MapGet("/notifications", async (
    string? recipient,
    bool? unreadOnly,
    int? page,
    int? pageSize,
    NotificationStoreService store,
    CancellationToken ct) =>
{
    var result = await store.QueryAsync(recipient, unreadOnly ?? false, page ?? 1, pageSize ?? 30, ct);
    return Results.Ok(result);
})
.WithName("GetNotifications");

// 2. GET /notifications/unread-count
app.MapGet("/notifications/unread-count", async (
    string? recipient,
    NotificationStoreService store,
    CancellationToken ct) =>
{
    var count = await store.GetUnreadCountAsync(recipient, ct);
    return Results.Ok(new { unreadCount = count });
})
.WithName("GetUnreadCount");

// 3. POST /notifications/{id}/read
app.MapPost("/notifications/{id:guid}/read", async (
    Guid id,
    NotificationStoreService store,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var item = await store.MarkAsReadAsync(id, ct);
    if (item is null)
    {
        return Results.NotFound(new ApiErrorResponse(
            $"Không tìm thấy thông báo '{id}'.",
            "NOT_FOUND",
            null,
            ctx.TraceIdentifier));
    }
    return Results.Ok(item);
})
.WithName("MarkNotificationRead");

// 4. POST /notifications/mark-all-read
app.MapPost("/notifications/mark-all-read", async (
    string? recipient,
    NotificationStoreService store,
    CancellationToken ct) =>
{
    var markedCount = await store.MarkAllAsReadAsync(recipient, ct);
    return Results.Ok(new { markedCount });
})
.WithName("MarkAllNotificationsRead");

// 5. GET /health
app.MapGet("/health", async (
    NotificationDbContext db,
    RabbitMqNotificationConsumer consumer,
    CancellationToken ct) =>
{
    var dbOk = await db.Database.CanConnectAsync(ct);
    var totalCount = dbOk ? await db.Notifications.CountAsync(ct) : 0;

    return Results.Ok(new
    {
        service = "Notification.Service",
        status = dbOk ? "Healthy" : "Unhealthy",
        timestamp = DateTimeOffset.UtcNow,
        sqlite = new { connected = dbOk, totalNotifications = totalCount },
        rabbitMqConsumer = new
        {
            state = consumer.ConnectionState,
            lastError = consumer.ConnectionState == "Connected" ? null : consumer.LastError
        }
    });
})
.WithName("NotificationHealthCheck");

app.Run();

static async Task InitializeDatabaseAsync(IServiceProvider services)
{
    using var scope = services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
    await db.Database.EnsureCreatedAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;");
}
