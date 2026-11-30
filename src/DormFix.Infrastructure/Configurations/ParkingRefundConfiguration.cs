using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class ParkingRefundConfiguration : IEntityTypeConfiguration<ParkingRefund>
{
    public void Configure(EntityTypeBuilder<ParkingRefund> builder)
    {
        builder.ToTable("parking_refunds");
        builder.HasKey(refund => refund.Id);
        builder.Property(refund => refund.Amount).HasPrecision(18, 2).IsRequired();
        builder.Property(refund => refund.CardReturnedAt).IsRequired();
        builder.Property(refund => refund.RefundedAt).IsRequired();
        builder.Property(refund => refund.CardReturnNote).HasMaxLength(500);
        builder.Property(refund => refund.RefundNote).HasMaxLength(500);

        builder.HasOne(refund => refund.ParkingContract)
            .WithMany(contract => contract.Refunds)
            .HasForeignKey(refund => refund.ParkingContractId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(refund => refund.RefundedByUser)
            .WithMany()
            .HasForeignKey(refund => refund.RefundedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(refund => refund.ParkingContractId);
    }
}
