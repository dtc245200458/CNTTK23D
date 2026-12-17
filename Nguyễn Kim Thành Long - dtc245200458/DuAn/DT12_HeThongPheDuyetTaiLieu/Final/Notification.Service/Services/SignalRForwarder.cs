using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Contracts.Dtos;

namespace Notification.Service.Services;

public sealed class SignalRForwarder(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<SignalRForwarder> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task ForwardAsync(IReadOnlyList<NotificationDto> notifications, CancellationToken ct)
    {
        if (notifications.Count == 0)
        {
            return;
        }

        var client = httpClientFactory.CreateClient("DocumentApi");
        var internalKey = configuration["DocumentApi:InternalApiKey"] ?? "dt12-internal-secret-key";

        using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/notifications/broadcast")
        {
            Content = JsonContent.Create(new BroadcastNotificationRequest(notifications), options: JsonOptions)
        };
        request.Headers.Add("X-Internal-Key", internalKey);

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Document.Api SignalR broadcast returned HTTP {StatusCode}. Notifications are safely saved in notifications.db.",
                    (int)response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Document.Api tạm thời chưa sẵn sàng để forward SignalR ({Error}). Thông báo đã được lưu an toàn trong notifications.db.",
                ex.Message);
        }
    }
}
