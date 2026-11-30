using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class ParkingRenewalRequestConfiguration : IEntityTypeConfiguration<ParkingRenewalRequest>
{
    public void Configure(EntityTypeBuilder<ParkingRenewalRequest> builder)
    {
        builder.ToTable("parking_renewal_requests");
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Months).IsRequired();
        builder.Property(request => request.ExpectedAmount).HasPrecision(18, 2).IsRequired();
        builder.Property(request => request.SePayCode).IsRequired().HasMaxLength(100);
        builder.Property(request => request.Status).HasConversion<int>().IsRequired();
        builder.Property(request => request.CreatedAt).IsRequired();
        builder.Property(request => request.PreviousEndDate).HasColumnType("date");
        builder.Property(request => request.NewEndDate).HasColumnType("date");

        builder.HasOne(request => request.ParkingContract)
            .WithMany(contract => contract.RenewalRequests)
            .HasForeignKey(request => request.ParkingContractId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(request => request.PaymentTransaction)
            .WithMany()
            .HasForeignKey(request => request.PaymentTransactionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(request => new { request.ParkingContractId, request.Status });
        builder.HasIndex(request => new { request.SePayCode, request.Status });
    }
}
