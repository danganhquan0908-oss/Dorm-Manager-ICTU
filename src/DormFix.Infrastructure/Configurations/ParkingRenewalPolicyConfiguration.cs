using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class ParkingRenewalPolicyConfiguration : IEntityTypeConfiguration<ParkingRenewalPolicy>
{
    public void Configure(EntityTypeBuilder<ParkingRenewalPolicy> builder)
    {
        builder.ToTable("parking_renewal_policies");
        builder.HasKey(policy => policy.Id);
        builder.Property(policy => policy.MaxRenewalMonths).IsRequired();
        builder.Property(policy => policy.MonthEndRule).HasConversion<int>().IsRequired();
        builder.Property(policy => policy.DefaultMonthlyFee).HasPrecision(18, 2).IsRequired();
        builder.Property(policy => policy.IsApproved).IsRequired();
        builder.Property(policy => policy.ApprovalReference).HasMaxLength(200);
        builder.Property(policy => policy.UpdatedBy).IsRequired().HasMaxLength(100);
        builder.Property(policy => policy.UpdatedAt).IsRequired();

        builder.HasOne(policy => policy.ApprovedByUser)
            .WithMany()
            .HasForeignKey(policy => policy.ApprovedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(policy => new { policy.IsApproved, policy.UpdatedAt });
    }
}
