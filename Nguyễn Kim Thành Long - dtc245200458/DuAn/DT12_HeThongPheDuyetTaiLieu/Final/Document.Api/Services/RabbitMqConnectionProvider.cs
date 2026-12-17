using System.Text;
using Document.Contracts;
using RabbitMQ.Client;

namespace Document.Api.Services;

public sealed class RabbitMqConnectionProvider : IAsyncDisposable
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<RabbitMqConnectionProvider> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private IConnection? _connection;
    private IChannel? _channel;
    private bool _topologyDeclared;

    public bool IsConnected => _connection is { IsOpen: true } && _channel is { IsOpen: true };
    public string? LastError { get; private set; }

    public RabbitMqConnectionProvider(
        IConfiguration configuration,
        ILogger<RabbitMqConnectionProvider> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<bool> TryEnsureConnectedAsync(CancellationToken ct = default)
    {
        if (IsConnected && _topologyDeclared)
        {
            return true;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (IsConnected && _topologyDeclared)
            {
                return true;
            }

            await DisposeConnectionInternalAsync();

            var factory = new ConnectionFactory
            {
                HostName = _configuration["RabbitMQ:HostName"] ?? "localhost",
                Port = int.TryParse(_configuration["RabbitMQ:Port"], out var port) ? port : 5672,
                UserName = _configuration["RabbitMQ:UserName"] ?? "guest",
                Password = _configuration["RabbitMQ:Password"] ?? "guest",
                VirtualHost = _configuration["RabbitMQ:VirtualHost"] ?? "/",
                RequestedConnectionTimeout = TimeSpan.FromSeconds(3)
            };

            _connection = await factory.CreateConnectionAsync("dt12-document-api-publisher", ct);
            _channel = await _connection.CreateChannelAsync(cancellationToken: ct);

            // Declare topology idempotently
            await _channel.ExchangeDeclareAsync(
                exchange: EventBusConstants.DeadLetterExchangeName,
                type: ExchangeType.Direct,
                durable: true,
                autoDelete: false,
                cancellationToken: ct);

            await _channel.QueueDeclareAsync(
                queue: EventBusConstants.NotificationsDlqName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                cancellationToken: ct);

            await _channel.QueueBindAsync(
                queue: EventBusConstants.NotificationsDlqName,
                exchange: EventBusConstants.DeadLetterExchangeName,
                routingKey: EventBusConstants.NotificationsDeadRoutingKey,
                cancellationToken: ct);

            await _channel.ExchangeDeclareAsync(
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

            await _channel.QueueDeclareAsync(
                queue: EventBusConstants.NotificationsQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: queueArgs,
                cancellationToken: ct);

            await _channel.QueueBindAsync(
                queue: EventBusConstants.NotificationsQueueName,
                exchange: EventBusConstants.ExchangeName,
                routingKey: EventBusConstants.NotificationsBindingPattern,
                cancellationToken: ct);

            _topologyDeclared = true;
            LastError = null;
            _logger.LogInformation("Connected to RabbitMQ ({Host}:{Port}) and declared topology.", factory.HostName, factory.Port);
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _topologyDeclared = false;
            await DisposeConnectionInternalAsync();
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task PublishAsync(
        string routingKey,
        string payloadJson,
        Guid eventId,
        string correlationId,
        CancellationToken ct = default)
    {
        if (!await TryEnsureConnectedAsync(ct))
        {
            throw new InvalidOperationException($"RabbitMQ chưa sẵn sàng: {LastError ?? "Không thể kết nối broker."}");
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_channel is null || !_channel.IsOpen)
            {
                throw new InvalidOperationException("RabbitMQ channel đã đóng.");
            }

            var body = Encoding.UTF8.GetBytes(payloadJson);
            var properties = new BasicProperties
            {
                DeliveryMode = DeliveryModes.Persistent,
                MessageId = eventId.ToString(),
                CorrelationId = correlationId,
                ContentType = "application/json",
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            };

            await _channel.BasicPublishAsync(
                exchange: EventBusConstants.ExchangeName,
                routingKey: routingKey,
                mandatory: false,
                basicProperties: properties,
                body: body,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _topologyDeclared = false;
            await DisposeConnectionInternalAsync();
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task DisposeConnectionInternalAsync()
    {
        if (_channel is not null)
        {
            try { await _channel.DisposeAsync(); } catch { /* ignore */ }
            _channel = null;
        }

        if (_connection is not null)
        {
            try { await _connection.DisposeAsync(); } catch { /* ignore */ }
            _connection = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _lock.WaitAsync();
        try
        {
            await DisposeConnectionInternalAsync();
        }
        finally
        {
            _lock.Release();
            _lock.Dispose();
        }
    }
}
