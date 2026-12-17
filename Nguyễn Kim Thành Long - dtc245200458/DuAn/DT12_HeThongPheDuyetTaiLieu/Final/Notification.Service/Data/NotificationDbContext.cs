using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Notification.Service.Entities;

namespace Notification.Service.Data;

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<NotificationEntity> Notifications => Set<NotificationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var dateTimeOffsetConverter = new ValueConverter<DateTimeOffset, string>(
            v => v.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

        var nullableDateTimeOffsetConverter = new ValueConverter<DateTimeOffset?, string?>(
            v => v.HasValue
                ? v.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)
                : null,
            v => string.IsNullOrWhiteSpace(v)
                ? null
                : DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

        modelBuilder.Entity<NotificationEntity>(entity =>
        {
            entity.ToTable("Notifications");
            entity.HasKey(n => n.Id);
            entity.Property(n => n.Channel).HasConversion<string>().HasMaxLength(30);
            entity.Property(n => n.CreatedAt).HasConversion(dateTimeOffsetConverter);
            entity.Property(n => n.ReadAt).HasConversion(nullableDateTimeOffsetConverter);

            // Idempotent Consumer: chống trùng lặp theo (EventId, Recipient)
            entity.HasIndex(n => new { n.EventId, n.Recipient }).IsUnique();
            entity.HasIndex(n => new { n.Recipient, n.IsRead, n.CreatedAt });
        });
    }
}
