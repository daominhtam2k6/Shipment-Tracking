using Microsoft.EntityFrameworkCore;
using Tracking.Contracts;

namespace Audit.Worker;

// Một dòng nhật ký = một sự kiện đã nhận
public sealed class AuditLog
{
    public Guid EventId { get; set; }
    public string TrackingCode { get; set; } = "";
    public ShipmentStatus? PreviousStatus { get; set; }
    public ShipmentStatus NewStatus { get; set; }
    public string Location { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }   // thời điểm sự kiện xảy ra
    public DateTimeOffset ReceivedAt { get; set; }   // thời điểm Audit nhận
}

public sealed class AuditDb(DbContextOptions<AuditDb> options) : DbContext(options)
{
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs");
            e.HasKey(x => x.EventId);   // EventId duy nhất: ghi trùng sẽ vi phạm khóa chính (mã 23505)
            e.Property(x => x.TrackingCode).HasMaxLength(20);
            e.Property(x => x.PreviousStatus).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.NewStatus).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TrackingCode, x.OccurredAt });
        });
    }
}