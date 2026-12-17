using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Contracts.Dtos;

namespace Document.Api.Services;

public sealed class NotificationProxyService(IHttpClientFactory httpClientFactory)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<PagedResult<NotificationDto>> GetNotificationsAsync(
        string? recipient,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        var query = new List<string>
        {
            $"unreadOnly={unreadOnly.ToString().ToLowerInvariant()}",
            $"page={Math.Max(1, page)}",
            $"pageSize={Math.Clamp(pageSize, 1, 100)}"
        };

        if (!string.IsNullOrWhiteSpace(recipient))
        {
            query.Add($"recipient={Uri.EscapeDataString(recipient.Trim())}");
        }

        var client = httpClientFactory.CreateClient("NotificationService");
        try
        {
            var response = await client.GetAsync($"/notifications?{string.Join("&", query)}", ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<PagedResult<NotificationDto>>(JsonOptions, ct);
            return result ?? new PagedResult<NotificationDto>([], 0, page, pageSize, 0);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new ServiceUnavailableException("Notification.Service (port 5002) hiện không khả dụng.", ex.Message);
        }
    }

    public async Task<int> GetUnreadCountAsync(string? recipient, CancellationToken ct)
    {
        var url = string.IsNullOrWhiteSpace(recipient)
            ? "/notifications/unread-count"
            : $"/notifications/unread-count?recipient={Uri.EscapeDataString(recipient.Trim())}";

        var client = httpClientFactory.CreateClient("NotificationService");
        try
        {
            var response = await client.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<UnreadCountPayload>(JsonOptions, ct);
            return payload?.UnreadCount ?? 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new ServiceUnavailableException("Notification.Service (port 5002) hiện không khả dụng.", ex.Message);
        }
    }

    public async Task<NotificationDto> MarkAsReadAsync(Guid id, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("NotificationService");
        try
        {
            var response = await client.PostAsync($"/notifications/{id}/read", null, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                throw new ResourceNotFoundException($"Không tìm thấy thông báo '{id}'.");
            }
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<NotificationDto>(JsonOptions, ct))!;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new ServiceUnavailableException("Notification.Service (port 5002) hiện không khả dụng.", ex.Message);
        }
    }

    public async Task<int> MarkAllAsReadAsync(string? recipient, CancellationToken ct)
    {
        var url = string.IsNullOrWhiteSpace(recipient)
            ? "/notifications/mark-all-read"
            : $"/notifications/mark-all-read?recipient={Uri.EscapeDataString(recipient.Trim())}";

        var client = httpClientFactory.CreateClient("NotificationService");
        try
        {
            var response = await client.PostAsync(url, null, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<MarkAllReadPayload>(JsonOptions, ct);
            return payload?.MarkedCount ?? 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new ServiceUnavailableException("Notification.Service (port 5002) hiện không khả dụng.", ex.Message);
        }
    }

    public async Task<(bool Online, string Status, string? Detail)> CheckHealthAsync(CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("NotificationService");
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            var response = await client.GetAsync("/health", cts.Token);
            if (response.IsSuccessStatusCode)
            {
                return (true, "Healthy", null);
            }
            return (false, "Degraded", $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, "Offline", ex.Message);
        }
    }

    private sealed record UnreadCountPayload(int UnreadCount);
    private sealed record MarkAllReadPayload(int MarkedCount);
}
