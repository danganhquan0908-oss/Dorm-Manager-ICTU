using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class TriageKeywordConfiguration : IEntityTypeConfiguration<TriageKeyword>
{
    public void Configure(EntityTypeBuilder<TriageKeyword> builder)
    {
        builder.ToTable("triage_keywords");

        builder.HasKey(k => k.Id);
        builder.Property(k => k.Id).ValueGeneratedOnAdd();

        builder.Property(k => k.Keyword)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(k => k.TargetPriority)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(k => k.IsNegativeMatch)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(k => k.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        builder.HasIndex(k => k.Keyword);
    }
}
