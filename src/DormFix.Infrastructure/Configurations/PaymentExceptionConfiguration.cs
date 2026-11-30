using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class PaymentExceptionConfiguration : IEntityTypeConfiguration<PaymentException>
{
    public void Configure(EntityTypeBuilder<PaymentException> builder)
    {
        builder.ToTable("payment_exceptions");
        builder.HasKey(ex => ex.Id);
        builder.Property(ex => ex.Id).ValueGeneratedNever();
        builder.Property(ex => ex.ReferenceCode).HasMaxLength(100);
        builder.Property(ex => ex.Gateway).IsRequired().HasMaxLength(50);
        builder.Property(ex => ex.AccountNumber).IsRequired().HasMaxLength(50);
        builder.Property(ex => ex.Amount).HasPrecision(18, 2).IsRequired();
        builder.Property(ex => ex.Content).IsRequired().HasMaxLength(500);
        builder.Property(ex => ex.Reason).IsRequired().HasMaxLength(500);
        builder.Property(ex => ex.ReceivedAt).IsRequired();
        builder.Property(ex => ex.Status).HasConversion<int>().IsRequired();
        builder.Property(ex => ex.AssignedRole).HasConversion<int>().IsRequired();
        builder.Property(ex => ex.ResolutionNote).HasMaxLength(500);

        builder.HasIndex(ex => ex.ReferenceCode).IsUnique().HasFilter("[ReferenceCode] IS NOT NULL");
        builder.HasIndex(ex => ex.SePayTransactionId).IsUnique().HasFilter("[SePayTransactionId] IS NOT NULL");
        builder.HasIndex(ex => new { ex.AssignedRole, ex.Status });

        builder.HasOne(ex => ex.Resolver)
            .WithMany()
            .HasForeignKey(ex => ex.ResolvedBy)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
