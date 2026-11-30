using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class MeterReadingAdjustmentConfiguration : IEntityTypeConfiguration<MeterReadingAdjustment>
{
    public void Configure(EntityTypeBuilder<MeterReadingAdjustment> builder)
    {
        builder.ToTable("meter_reading_adjustments");
        builder.HasKey(adj => adj.Id);
        builder.Property(adj => adj.Id).ValueGeneratedNever();
        builder.Property(adj => adj.PreviousElectricMeterCode).HasMaxLength(50);
        builder.Property(adj => adj.NewElectricMeterCode).HasMaxLength(50);
        builder.Property(adj => adj.PreviousWaterMeterCode).HasMaxLength(50);
        builder.Property(adj => adj.NewWaterMeterCode).HasMaxLength(50);
        builder.Property(adj => adj.Reason).IsRequired().HasMaxLength(500);
        builder.Property(adj => adj.AdjustedAt).IsRequired();

        builder.HasOne(adj => adj.UtilityMeterRecord)
            .WithMany(record => record.Adjustments)
            .HasForeignKey(adj => adj.UtilityMeterRecordId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(adj => adj.Adjuster)
            .WithMany()
            .HasForeignKey(adj => adj.AdjustedBy)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
