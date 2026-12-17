using Document.Contracts;
using Document.Contracts.Dtos;
using Microsoft.EntityFrameworkCore;
using Notification.Service.Data;
using Notification.Service.Entities;

namespace Notification.Service.Services;

public sealed class NotificationStoreService(NotificationDbContext db)
{
    public async Task<PagedResult<NotificationDto>> QueryAsync(
        string? recipient,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        var q = db.Notifications.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(recipient))
        {
            var r = recipient.Trim().ToLowerInvariant();
            q = q.Where(n => n.Recipient.ToLower() == r);
        }

        if (unreadOnly)
        {
            q = q.Where(n => !n.IsRead);
        }

        var totalCount = await q.CountAsync(ct);
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 100);
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)safePageSize);

        var items = await q
            .OrderByDescending(n => n.CreatedAt)
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .ToListAsync(ct);

        return new PagedResult<NotificationDto>(
            items.Select(MapToDto).ToList(),
            totalCount,
            safePage,
            safePageSize,
            totalPages);
    }

    public async Task<int> GetUnreadCountAsync(string? recipient, CancellationToken ct)
    {
        var q = db.Notifications.AsNoTracking().Where(n => !n.IsRead);
        if (!string.IsNullOrWhiteSpace(recipient))
        {
            var r = recipient.Trim().ToLowerInvariant();
            q = q.Where(n => n.Recipient.ToLower() == r);
        }
        return await q.CountAsync(ct);
    }

    public async Task<NotificationDto?> MarkAsReadAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.Notifications.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (entity is null)
        {
            return null;
        }

        if (!entity.IsRead)
        {
            entity.IsRead = true;
            entity.ReadAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return MapToDto(entity);
    }

    public async Task<int> MarkAllAsReadAsync(string? recipient, CancellationToken ct)
    {
        var q = db.Notifications.Where(n => !n.IsRead);
        if (!string.IsNullOrWhiteSpace(recipient))
        {
            var r = recipient.Trim().ToLowerInvariant();
            q = q.Where(n => n.Recipient.ToLower() == r);
        }

        var items = await q.ToListAsync(ct);
        if (items.Count == 0)
        {
            return 0;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var item in items)
        {
            item.IsRead = true;
            item.ReadAt = now;
        }

        await db.SaveChangesAsync(ct);
        return items.Count;
    }

    public static NotificationDto MapToDto(NotificationEntity n) => new(
        n.Id,
        n.EventId,
        n.DocumentId,
        n.EventType,
        n.Recipient,
        n.Title,
        n.Message,
        n.Channel,
        n.IsRead,
        n.CreatedAt,
        n.ReadAt);
}
