using Microsoft.EntityFrameworkCore;
using Tracking.Contracts;

namespace Tracking.Api;

public sealed class ShipmentEntity
{
    public string TrackingCode { get; set; } = "";
    public string SenderName { get; set; } = "";
    public string SenderAddress { get; set; } = "";
    public string ReceiverName { get; set; } = "";
    public string ReceiverAddress { get; set; } = "";
    public ShipmentStatus Status { get; set; }
    public string CurrentLocation { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }

    public uint Version { get; set; }

    public List<ShipmentEventEntity> Events { get; set; } = [];
}

public sealed class ShipmentEventEntity
{
    public Guid EventId { get; set; }
    public string TrackingCode { get; set; } = "";
    public ShipmentStatus Status { get; set; }
    public string Location { get; set; } = "";
    public string? Note { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

public sealed class ShipmentDb(DbContextOptions<ShipmentDb> options) : DbContext(options)
{
    public DbSet<ShipmentEntity> Shipments => Set<ShipmentEntity>();
    public DbSet<ShipmentEventEntity> Events => Set<ShipmentEventEntity>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ShipmentEntity>(e =>
        {
            e.ToTable("shipments");
            e.HasKey(x => x.TrackingCode);
            e.Property(x => x.TrackingCode).HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20); // lưu chữ, đọc DB vẫn hiểu
            e.Property(x => x.Version).IsRowVersion();                          // = xmin
            e.HasMany(x => x.Events).WithOne().HasForeignKey(x => x.TrackingCode);
        });

        b.Entity<ShipmentEventEntity>(e =>
        {
            e.ToTable("shipment_events");
            e.HasKey(x => x.EventId);
            e.Property(x => x.TrackingCode).HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TrackingCode, x.OccurredAt }); // lấy lịch sử theo thứ tự nhanh
        });
    }
}