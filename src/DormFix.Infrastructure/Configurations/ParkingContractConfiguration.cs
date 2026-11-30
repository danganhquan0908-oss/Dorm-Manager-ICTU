using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class ParkingContractConfiguration : IEntityTypeConfiguration<ParkingContract>
{
    public void Configure(EntityTypeBuilder<ParkingContract> builder)
    {
        builder.ToTable("parking_contracts");
        builder.HasKey(contract => contract.Id);
        builder.Property(contract => contract.StudentMssv).IsRequired().HasMaxLength(20);
        builder.Property(contract => contract.StartDate).HasColumnType("date").IsRequired();
        builder.Property(contract => contract.EndDate).HasColumnType("date").IsRequired();
        builder.Property(contract => contract.MonthlyFee).HasPrecision(18, 2).IsRequired();
        builder.Property(contract => contract.SePayCode).HasMaxLength(100);
        builder.Property(contract => contract.Status).IsRequired().HasMaxLength(40);
        builder.Property(contract => contract.CardChipReturnNote).HasMaxLength(500);
        builder.Property(contract => contract.RefundAmount).HasPrecision(18, 2);
        builder.Property(contract => contract.RefundNote).HasMaxLength(500);
        builder.Property(contract => contract.ExpiryReminderSentForEndDate).HasColumnType("date");
        builder.Property(contract => contract.ExpiryReminderLastError).HasMaxLength(500);
        builder.HasOne(contract => contract.Vehicle)
            .WithMany(vehicle => vehicle.Contracts)
            .HasForeignKey(contract => contract.VehicleId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(contract => contract.CardChipReturnedByUser)
            .WithMany().HasForeignKey(contract => contract.CardChipReturnedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(contract => contract.RefundedByUser)
            .WithMany().HasForeignKey(contract => contract.RefundedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(contract => new { contract.StudentMssv, contract.Status });
        builder.HasIndex(contract => new { contract.Status, contract.EndDate });
    }
}
