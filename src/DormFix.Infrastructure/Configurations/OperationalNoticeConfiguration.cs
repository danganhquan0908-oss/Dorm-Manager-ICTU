using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class OperationalNoticeConfiguration : IEntityTypeConfiguration<OperationalNotice>
{
    public void Configure(EntityTypeBuilder<OperationalNotice> builder)
    {
        builder.ToTable("operational_notices", table =>
        {
            table.HasCheckConstraint("CK_operational_notices_target_scope", "[TargetScope] IN (1, 2, 3)");
        });

        builder.HasKey(notice => notice.Id);
        builder.Property(notice => notice.Id).ValueGeneratedNever();
        builder.Property(notice => notice.Title).IsRequired().HasMaxLength(200);
        builder.Property(notice => notice.Content).IsRequired().HasMaxLength(10000);
        builder.Property(notice => notice.Priority).HasConversion<int>().IsRequired();
        builder.Property(notice => notice.TargetScope).HasConversion<int>().IsRequired();
        builder.Property(notice => notice.CreatedAt).IsRequired();
        builder.Property(notice => notice.IsActive).IsRequired().HasDefaultValue(true);
        builder.Property(notice => notice.Category).IsRequired().HasMaxLength(30);
        builder.Property(notice => notice.Version).IsRequired().HasDefaultValue(1);

        builder.HasOne(notice => notice.Publisher)
            .WithMany()
            .HasForeignKey(notice => notice.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(notice => new { notice.IsActive, notice.Priority, notice.CreatedAt });
        builder.HasIndex(notice => new { notice.Category, notice.IsActive, notice.ExpectedEndAt });
    }
}
