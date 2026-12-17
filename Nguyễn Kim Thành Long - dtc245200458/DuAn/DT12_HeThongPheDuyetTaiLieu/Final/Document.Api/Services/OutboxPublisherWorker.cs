using Document.Api.Data;
using Document.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Document.Api.Services;

public sealed class OutboxPublisherWorker(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnectionProvider rabbitMq,
    ILogger<OutboxPublisherWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(1500);
    private const int MaxRetries = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OutboxPublisherWorker started.");

        // Attempt initial connection without failing startup
        await rabbitMq.TryEnsureConnectedAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingMessagesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unexpected error in OutboxPublisherWorker loop.");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ProcessPendingMessagesAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DocumentDbContext>();

        var now = DateTimeOffset.UtcNow;
        var candidates = await db.OutboxMessages
            .Where(m => m.Status == OutboxStatus.Pending)
            .OrderBy(m => m.OccurredAt)
            .Take(30)
            .ToListAsync(ct);

        var dueMessages = candidates
            .Where(m => m.NextAttemptAt is null || m.NextAttemptAt <= now)
            .Take(15)
            .ToList();

        if (dueMessages.Count == 0)
        {
            return;
        }

        if (!await rabbitMq.TryEnsureConnectedAsync(ct))
        {
            foreach (var msg in dueMessages)
            {
                msg.LastError = rabbitMq.LastError ?? "RabbitMQ broker chưa sẵn sàng.";
            }
            await db.SaveChangesAsync(ct);
            return;
        }

        foreach (var msg in dueMessages)
        {
            try
            {
                await rabbitMq.PublishAsync(
                    msg.RoutingKey,
                    msg.PayloadJson,
                    msg.EventId,
                    msg.CorrelationId,
                    ct);

                msg.Status = OutboxStatus.Published;
                msg.ProcessedAt = DateTimeOffset.UtcNow;
                msg.LastError = null;
                logger.LogInformation("Outbox published {EventType} ({EventId}) to {RoutingKey}.",
                    msg.EventType, msg.EventId, msg.RoutingKey);
            }
            catch (Exception ex)
            {
                msg.RetryCount += 1;
                msg.LastError = ex.Message.Length > 1900 ? ex.Message[..1900] : ex.Message;

                if (msg.RetryCount >= MaxRetries)
                {
                    msg.Status = OutboxStatus.Failed;
                    logger.LogError(ex, "Outbox message {EventId} exceeded {MaxRetries} retries and marked Failed.",
                        msg.EventId, MaxRetries);
                }
                else
                {
                    var delaySeconds = Math.Pow(2, msg.RetryCount); // 2, 4, 8, 16, 32
                    msg.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);
                    logger.LogWarning("Outbox publish failed for {EventId} (attempt {Retry}/{Max}). Next retry in {Delay}s.",
                        msg.EventId, msg.RetryCount, MaxRetries, delaySeconds);
                }
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
