using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class PaymentTransactionConfiguration : IEntityTypeConfiguration<PaymentTransaction>
{
    public void Configure(EntityTypeBuilder<PaymentTransaction> builder)
    {
        builder.ToTable("payment_transactions");
        builder.HasKey(tx => tx.Id);
        builder.Property(tx => tx.Id).ValueGeneratedNever();
        builder.Property(tx => tx.ReferenceCode).IsRequired().HasMaxLength(100);
        builder.Property(tx => tx.SePayTransactionId).IsRequired();
        builder.Property(tx => tx.Gateway).IsRequired().HasMaxLength(50);
        builder.Property(tx => tx.AccountNumber).IsRequired().HasMaxLength(50);
        builder.Property(tx => tx.Amount).HasPrecision(18, 2).IsRequired();
        builder.Property(tx => tx.Content).IsRequired().HasMaxLength(500);
        builder.Property(tx => tx.TransactionType).HasConversion<int>().IsRequired();
        builder.Property(tx => tx.TransactionDateUtc).IsRequired();
        builder.Property(tx => tx.CreatedAt).IsRequired();

        builder.HasIndex(tx => tx.ReferenceCode).IsUnique();
        builder.HasIndex(tx => tx.SePayTransactionId).IsUnique();
    }
}
