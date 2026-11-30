using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class UtilityMeterRecordConfiguration : IEntityTypeConfiguration<UtilityMeterRecord>
{
    public void Configure(EntityTypeBuilder<UtilityMeterRecord> builder)
    {
        builder.ToTable("utility_meter_records");
        builder.HasKey(record => record.Id);
        builder.Property(record => record.Id).ValueGeneratedNever();
        builder.Property(record => record.PeriodMonth).IsRequired();
        builder.Property(record => record.PeriodYear).IsRequired();
        builder.Property(record => record.ElectricOldIndex).IsRequired();
        builder.Property(record => record.ElectricNewIndex).IsRequired();
        builder.Property(record => record.WaterOldIndex).IsRequired();
        builder.Property(record => record.WaterNewIndex).IsRequired();
        builder.Property(record => record.ElectricMeterCode).HasMaxLength(50);
        builder.Property(record => record.WaterMeterCode).HasMaxLength(50);
        builder.Property(record => record.RecordedAt).IsRequired();

        builder.HasIndex(record => new { record.RoomId, record.PeriodYear, record.PeriodMonth }).IsUnique();

        builder.HasOne(record => record.Room)
            .WithMany(room => room.UtilityMeterRecords)
            .HasForeignKey(record => record.RoomId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(record => record.Recorder)
            .WithMany()
            .HasForeignKey(record => record.RecordedBy)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
