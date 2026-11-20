using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class SosAlertConfiguration : IEntityTypeConfiguration<SosAlert>
{
    public void Configure(EntityTypeBuilder<SosAlert> builder)
    {
        builder.ToTable("sos_alerts");
        builder.HasKey(alert => alert.Id);
        builder.Property(alert => alert.StudentMssv).IsRequired().HasMaxLength(20);
        builder.Property(alert => alert.SosType).HasConversion<int>().IsRequired();
        builder.Property(alert => alert.Status).HasConversion<int>().IsRequired();
        builder.Property(alert => alert.TriggeredAt).IsRequired();
        builder.Property(alert => alert.TriggerCount).HasDefaultValue(1).IsRequired();
        builder.Property(alert => alert.HandledBy).HasMaxLength(100);
        builder.Property(alert => alert.RequestDeduplicationKey).HasMaxLength(64);
        builder.HasIndex(alert => alert.RequestDeduplicationKey).IsUnique().HasFilter("[RequestDeduplicationKey] IS NOT NULL");
        builder.HasIndex(alert => new { alert.StudentMssv, alert.Status });
        builder.HasOne(alert => alert.Room).WithMany().HasForeignKey(alert => alert.RoomId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(alert => alert.AcknowledgingWarden).WithMany().HasForeignKey(alert => alert.AcknowledgedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
