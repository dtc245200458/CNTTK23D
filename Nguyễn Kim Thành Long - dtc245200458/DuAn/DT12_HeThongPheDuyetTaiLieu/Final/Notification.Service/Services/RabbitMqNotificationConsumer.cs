using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Contracts;
using Document.Contracts.Dtos;
using Document.Contracts.Events;
using Microsoft.EntityFrameworkCore;
using Notification.Service.Data;
using Notification.Service.Entities;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Notification.Service.Services;

public sealed class RabbitMqNotificationConsumer(
    IServiceScopeFactory scopeFactory,
    SignalRForwarder signalRForwarder,
    IConfiguration configuration,
    ILogger<RabbitMqNotificationConsumer> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private const int MaxRetries = 3;

    public string ConnectionState { get; private set; } = "Starting";
    public string? LastError { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoffSeconds = 2;

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                var factory = new ConnectionFactory
                {
                    HostName = configuration["RabbitMQ:HostName"] ?? "localhost",
                    Port = int.TryParse(configuration["RabbitMQ:Port"], out var port) ? port : 5672,
                    UserName = configuration["RabbitMQ:UserName"] ?? "guest",
                    Password = configuration["RabbitMQ:Password"] ?? "guest",
                    VirtualHost = configuration["RabbitMQ:VirtualHost"] ?? "/",
                    RequestedConnectionTimeout = TimeSpan.FromSeconds(3)
                };

                connection = await factory.CreateConnectionAsync("dt12-notification-consumer", stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await DeclareTopologyAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(channel, ea, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: EventBusConstants.NotificationsQueueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                ConnectionState = "Connected";
                LastError = null;
                backoffSeconds = 2;
                logger.LogInformation("RabbitMQ Consumer connected and listening on '{Queue}'.",
                    EventBusConstants.NotificationsQueueName);

                while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                ConnectionState = "Reconnecting";
                LastError = ex.Message;
                logger.LogWarning("RabbitMQ Consumer chưa kết nối được ({Error}). Thử lại sau {Delay}s...",
                    ex.Message, backoffSeconds);
            }
            finally
            {
                if (channel is not null)
                {
                    try { await channel.DisposeAsync(); } catch { /* ignore */ }
                }
                if (connection is not null)
                {
                    try { await connection.DisposeAsync(); } catch { /* ignore */ }
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                backoffSeconds = Math.Min(backoffSeconds * 2, 16);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static async Task DeclareTopologyAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(
            exchange: EventBusConstants.DeadLetterExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: ct);

        await channel.QueueDeclareAsync(
            queue: EventBusConstants.NotificationsDlqName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: ct);

        await channel.QueueBindAsync(
            queue: EventBusConstants.NotificationsDlqName,
            exchange: EventBusConstants.DeadLetterExchangeName,
            routingKey: EventBusConstants.NotificationsDeadRoutingKey,
            cancellationToken: ct);

        await channel.ExchangeDeclareAsync(
            exchange: EventBusConstants.ExchangeName,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: ct);

        var queueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = EventBusConstants.DeadLetterExchangeName,
            ["x-dead-letter-routing-key"] = EventBusConstants.NotificationsDeadRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: EventBusConstants.NotificationsQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArgs,
            cancellationToken: ct);

        await channel.QueueBindAsync(
            queue: EventBusConstants.NotificationsQueueName,
            exchange: EventBusConstants.ExchangeName,
            routingKey: EventBusConstants.NotificationsBindingPattern,
            cancellationToken: ct);
    }

    private async Task HandleMessageAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        try
        {
            var json = Encoding.UTF8.GetString(ea.Body.ToArray());
            var evt = JsonSerializer.Deserialize<DocumentDomainEvent>(json, JsonOptions);
            if (evt is null)
            {
                logger.LogWarning("Invalid event payload (null). Sending to DLQ.");
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: ct);
                return;
            }

            var drafts = BuildNotificationsForEvent(evt, ea.RoutingKey);
            var savedDtos = new List<NotificationDto>();

            using (var scope = scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

                foreach (var item in drafts)
                {
                    var exists = await db.Notifications.AnyAsync(
                        n => n.EventId == item.EventId && n.Recipient == item.Recipient, ct);

                    if (exists)
                    {
                        logger.LogDebug("Duplicate event {EventId} for {Recipient} ignored (Idempotent Consumer).",
                            item.EventId, item.Recipient);
                        continue;
                    }

                    db.Notifications.Add(item);
                    savedDtos.Add(NotificationStoreService.MapToDto(item));

                    Console.ForegroundColor = ConsoleColor.Cyan;
                    Console.Write($"[{DateTimeOffset.Now:HH:mm:ss}] ");
                    Console.ResetColor();
                    Console.Write($"[{ea.RoutingKey}] -> ");
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.Write(item.Recipient);
                    Console.ResetColor();
                    Console.WriteLine($" | {item.Title} (EventId: {item.EventId})");
                }

                if (savedDtos.Count > 0)
                {
                    await db.SaveChangesAsync(ct);
                }
            }

            if (savedDtos.Count > 0)
            {
                await signalRForwarder.ForwardAsync(savedDtos, ct);
            }

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: ct);
        }
        catch (Exception ex)
        {
            var retryCount = GetRetryCount(ea.BasicProperties);
            if (retryCount >= MaxRetries)
            {
                logger.LogError(ex, "Message deliveryTag={Tag} failed after {Retries} retries -> DLQ.",
                    ea.DeliveryTag, retryCount);
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: ct);
            }
            else
            {
                var nextRetry = retryCount + 1;
                logger.LogWarning(ex, "Processing failed for deliveryTag={Tag}. Retrying ({Next}/{Max}).",
                    ea.DeliveryTag, nextRetry, MaxRetries);

                var headers = ea.BasicProperties.Headers is not null
                    ? new Dictionary<string, object?>(ea.BasicProperties.Headers)
                    : new Dictionary<string, object?>();
                headers["x-retry-count"] = nextRetry;

                var props = new BasicProperties
                {
                    DeliveryMode = DeliveryModes.Persistent,
                    MessageId = ea.BasicProperties.MessageId,
                    CorrelationId = ea.BasicProperties.CorrelationId,
                    ContentType = ea.BasicProperties.ContentType ?? "application/json",
                    Headers = headers
                };

                await channel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: EventBusConstants.NotificationsQueueName,
                    mandatory: false,
                    basicProperties: props,
                    body: ea.Body,
                    cancellationToken: ct);

                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: ct);
            }
        }
    }

    private static int GetRetryCount(IReadOnlyBasicProperties? props)
    {
        if (props?.Headers is null || !props.Headers.TryGetValue("x-retry-count", out var raw) || raw is null)
        {
            return 0;
        }

        return raw switch
        {
            int i => i,
            long l => (int)l,
            byte b => b,
            _ => int.TryParse(raw.ToString(), out var parsed) ? parsed : 0
        };
    }

    private static List<NotificationEntity> BuildNotificationsForEvent(DocumentDomainEvent evt, string routingKey)
    {
        var now = DateTimeOffset.UtcNow;
        var list = new List<NotificationEntity>();

        void Add(string recipient, string title, string message)
        {
            if (string.IsNullOrWhiteSpace(recipient))
            {
                return;
            }

            if (list.Any(x => string.Equals(x.Recipient, recipient, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            list.Add(new NotificationEntity
            {
                Id = Guid.NewGuid(),
                EventId = evt.EventId,
                DocumentId = evt.DocumentId,
                EventType = evt.EventType,
                Recipient = recipient.Trim(),
                Title = title,
                Message = message,
                Channel = NotificationChannel.InApp,
                IsRead = false,
                CreatedAt = now
            });
        }

        switch (routingKey)
        {
            case EventBusConstants.RoutingKeys.Created:
                Add(evt.Creator,
                    "Đã tạo bản nháp mới",
                    $"Tài liệu '{evt.Title}' (v{evt.Version}) đã được lưu ở trạng thái Draft.");
                break;

            case EventBusConstants.RoutingKeys.Submitted:
                Add(evt.Approver,
                    "Cần phê duyệt tài liệu",
                    $"'{evt.Title}' được gửi bởi {evt.Creator} (Mức độ: {evt.Priority}).");
                Add(evt.Creator,
                    "Đã gửi duyệt thành công",
                    $"Tài liệu '{evt.Title}' đã chuyển tới {evt.Approver} chờ phê duyệt.");
                break;

            case EventBusConstants.RoutingKeys.Approved:
                Add(evt.Creator,
                    "Tài liệu đã được phê duyệt",
                    $"'{evt.Title}' đã được {evt.PerformedBy} phê duyệt. Ghi chú: {evt.Note}");
                Add(evt.Approver,
                    "Xác nhận đã phê duyệt",
                    $"Bạn đã phê duyệt tài liệu '{evt.Title}' của {evt.Creator}.");
                break;

            case EventBusConstants.RoutingKeys.Rejected:
                Add(evt.Creator,
                    "Tài liệu bị từ chối",
                    $"'{evt.Title}' bị {evt.PerformedBy} từ chối. Lý do: {evt.Note}");
                Add(evt.Approver,
                    "Xác nhận đã từ chối",
                    $"Bạn đã từ chối tài liệu '{evt.Title}' của {evt.Creator}.");
                break;

            case EventBusConstants.RoutingKeys.Revised:
                Add(evt.Creator,
                    "Đã mở lại bản nháp",
                    $"Tài liệu '{evt.Title}' đã chuyển về Draft (v{evt.Version}) để chỉnh sửa và gửi lại.");
                break;

            case EventBusConstants.RoutingKeys.Cancelled:
                if (evt.FromStatus == DocumentStatus.Submitted)
                {
                    Add(evt.Approver,
                        "Tài liệu chờ duyệt đã bị hủy",
                        $"'{evt.Title}' đã bị {evt.PerformedBy} hủy bỏ.");
                }
                Add(evt.Creator,
                    "Tài liệu đã được hủy",
                    $"Tài liệu '{evt.Title}' đã chuyển sang trạng thái Cancelled.");
                break;

            case EventBusConstants.RoutingKeys.Commented:
                var target = string.Equals(evt.PerformedBy, evt.Creator, StringComparison.OrdinalIgnoreCase)
                    ? evt.Approver
                    : evt.Creator;
                Add(target,
                    $"Bình luận mới từ {evt.PerformedBy}",
                    $"Trên tài liệu '{evt.Title}': \"{evt.Note}\"");
                break;

            default:
                Add(evt.Creator, $"Sự kiện {evt.EventType}", $"Tài liệu '{evt.Title}' vừa cập nhật.");
                break;
        }

        return list;
    }
}
