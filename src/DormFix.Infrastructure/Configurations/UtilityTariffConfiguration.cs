using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class UtilityTariffConfiguration : IEntityTypeConfiguration<UtilityTariff>
{
    public void Configure(EntityTypeBuilder<UtilityTariff> builder)
    {
        builder.ToTable("utility_tariffs");
        builder.HasKey(tariff => tariff.Id);
        builder.Property(tariff => tariff.Id).ValueGeneratedNever();
        builder.Property(tariff => tariff.PricingModel).HasConversion<int>().IsRequired();
        builder.Property(tariff => tariff.TaxPolicy).HasConversion<int>().IsRequired();
        builder.Property(tariff => tariff.VatRatePercent).HasPrecision(5, 2).IsRequired();
        builder.Property(tariff => tariff.ElectricRate).HasPrecision(18, 4).IsRequired();
        builder.Property(tariff => tariff.WaterRate).HasPrecision(18, 4).IsRequired();
        builder.Property(tariff => tariff.EffectiveFrom).HasColumnType("date").IsRequired();
        builder.Property(tariff => tariff.EffectiveTo).HasColumnType("date");
        builder.Property(tariff => tariff.IsApproved).IsRequired();
        builder.Property(tariff => tariff.ApprovalReference).HasMaxLength(200);
        builder.Property(tariff => tariff.CreatedBy).IsRequired().HasMaxLength(100);
        builder.Property(tariff => tariff.CreatedAt).IsRequired();

        builder.HasOne(tariff => tariff.Approver)
            .WithMany()
            .HasForeignKey(tariff => tariff.ApprovedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(tariff => new { tariff.IsApproved, tariff.EffectiveFrom, tariff.EffectiveTo });
    }
}
