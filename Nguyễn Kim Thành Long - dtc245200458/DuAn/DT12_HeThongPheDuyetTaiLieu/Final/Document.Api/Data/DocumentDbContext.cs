using System.Globalization;
using Document.Api.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Document.Api.Data;

public sealed class DocumentDbContext(DbContextOptions<DocumentDbContext> options) : DbContext(options)
{
    public DbSet<DocumentEntity> Documents => Set<DocumentEntity>();
    public DbSet<DocumentHistoryEntity> DocumentHistories => Set<DocumentHistoryEntity>();
    public DbSet<DocumentCommentEntity> DocumentComments => Set<DocumentCommentEntity>();
    public DbSet<DocumentAttachmentEntity> DocumentAttachments => Set<DocumentAttachmentEntity>();
    public DbSet<OutboxMessageEntity> OutboxMessages => Set<OutboxMessageEntity>();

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

        modelBuilder.Entity<DocumentEntity>(entity =>
        {
            entity.ToTable("Documents");
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Status).HasConversion<string>().HasMaxLength(30);
            entity.Property(d => d.Priority).HasConversion<string>().HasMaxLength(30);
            entity.Property(d => d.Version).IsConcurrencyToken();
            entity.Property(d => d.DueDate).HasConversion(nullableDateTimeOffsetConverter);
            entity.Property(d => d.CreatedAt).HasConversion(dateTimeOffsetConverter);
            entity.Property(d => d.UpdatedAt).HasConversion(dateTimeOffsetConverter);
            entity.Property(d => d.SubmittedAt).HasConversion(nullableDateTimeOffsetConverter);
            entity.Property(d => d.CompletedAt).HasConversion(nullableDateTimeOffsetConverter);
            entity.HasQueryFilter(d => !d.IsDeleted);

            entity.HasIndex(d => d.Status);
            entity.HasIndex(d => d.Creator);
            entity.HasIndex(d => d.Approver);
            entity.HasIndex(d => d.UpdatedAt);

            entity.HasMany(d => d.History)
                .WithOne(h => h.Document)
                .HasForeignKey(h => h.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(d => d.Comments)
                .WithOne(c => c.Document)
                .HasForeignKey(c => c.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(d => d.Attachments)
                .WithOne(a => a.Document)
                .HasForeignKey(a => a.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DocumentHistoryEntity>(entity =>
        {
            entity.ToTable("DocumentHistories");
            entity.HasKey(h => h.HistoryId);
            entity.Property(h => h.FromStatus).HasConversion<string?>().HasMaxLength(30);
            entity.Property(h => h.ToStatus).HasConversion<string>().HasMaxLength(30);
            entity.Property(h => h.Timestamp).HasConversion(dateTimeOffsetConverter);

            entity.HasIndex(h => h.DocumentId);
            entity.HasIndex(h => new { h.Action, h.IdempotencyKey })
                .IsUnique()
                .HasFilter("[IdempotencyKey] IS NOT NULL");
        });

        modelBuilder.Entity<DocumentCommentEntity>(entity =>
        {
            entity.ToTable("DocumentComments");
            entity.HasKey(c => c.CommentId);
            entity.Property(c => c.CreatedAt).HasConversion(dateTimeOffsetConverter);
            entity.HasIndex(c => c.DocumentId);
        });

        modelBuilder.Entity<DocumentAttachmentEntity>(entity =>
        {
            entity.ToTable("DocumentAttachments");
            entity.HasKey(a => a.AttachmentId);
            entity.Property(a => a.UploadedAt).HasConversion(dateTimeOffsetConverter);
            entity.HasIndex(a => a.DocumentId);
        });

        modelBuilder.Entity<OutboxMessageEntity>(entity =>
        {
            entity.ToTable("OutboxMessages");
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(o => o.OccurredAt).HasConversion(dateTimeOffsetConverter);
            entity.Property(o => o.NextAttemptAt).HasConversion(nullableDateTimeOffsetConverter);
            entity.Property(o => o.ProcessedAt).HasConversion(nullableDateTimeOffsetConverter);

            entity.HasIndex(o => o.EventId).IsUnique();
            entity.HasIndex(o => new { o.Status, o.NextAttemptAt });
        });
    }
}
