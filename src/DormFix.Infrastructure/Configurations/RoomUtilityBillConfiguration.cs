using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class RoomUtilityBillConfiguration : IEntityTypeConfiguration<RoomUtilityBill>
{
    public void Configure(EntityTypeBuilder<RoomUtilityBill> builder)
    {
        builder.ToTable("room_utility_bills");
        builder.HasKey(bill => bill.Id);
        builder.Property(bill => bill.Id).ValueGeneratedNever();
        builder.Property(bill => bill.PeriodMonth).IsRequired();
        builder.Property(bill => bill.PeriodYear).IsRequired();
        builder.Property(bill => bill.ElectricConsumption).HasPrecision(18, 3).IsRequired();
        builder.Property(bill => bill.WaterConsumption).HasPrecision(18, 3).IsRequired();
        builder.Property(bill => bill.ElectricAmount).HasPrecision(18, 0).IsRequired();
        builder.Property(bill => bill.WaterAmount).HasPrecision(18, 0).IsRequired();
        builder.Property(bill => bill.TotalAmount).HasPrecision(18, 0).IsRequired();
        builder.Property(bill => bill.TariffBreakdownJson).IsRequired();
        builder.Property(bill => bill.SePayCode).IsRequired().HasMaxLength(50);
        builder.Property(bill => bill.Status).HasConversion<int>().IsRequired();
        builder.Property(bill => bill.DueDate).HasColumnType("date").IsRequired();
        builder.Property(bill => bill.PaidByStudentMssv).HasMaxLength(20);
        builder.Property(bill => bill.PaidByStudentName).HasMaxLength(200);
        builder.Property(bill => bill.CreatedAt).IsRequired();
        builder.Property(bill => bill.UpdatedAt).IsRequired();

        builder.HasIndex(bill => new { bill.RoomId, bill.PeriodYear, bill.PeriodMonth }).IsUnique();
        builder.HasIndex(bill => new { bill.SePayCode, bill.Status });

        builder.HasOne(bill => bill.Room)
            .WithMany(room => room.UtilityBills)
            .HasForeignKey(bill => bill.RoomId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(bill => bill.MeterRecord)
            .WithMany()
            .HasForeignKey(bill => bill.UtilityMeterRecordId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(bill => bill.PaymentTransaction)
            .WithMany()
            .HasForeignKey(bill => bill.PaymentTransactionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
