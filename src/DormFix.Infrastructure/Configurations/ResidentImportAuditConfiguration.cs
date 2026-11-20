using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class ResidentImportAuditConfiguration : IEntityTypeConfiguration<ResidentImportAudit>
{
    public void Configure(EntityTypeBuilder<ResidentImportAudit> builder)
    {
        builder.ToTable("resident_import_audits");
        builder.HasKey(audit => audit.Id);
        builder.Property(audit => audit.Id).ValueGeneratedNever();
        builder.Property(audit => audit.ImportedAt).IsRequired();
        builder.Property(audit => audit.TotalRows).IsRequired();
        builder.Property(audit => audit.AcceptedRows).IsRequired();
        builder.Property(audit => audit.UpdatedRows).IsRequired();
        builder.Property(audit => audit.RejectedRows).IsRequired();
        builder.Property(audit => audit.RejectedReasonsJson).IsRequired();
        builder.HasOne(audit => audit.Importer)
            .WithMany()
            .HasForeignKey(audit => audit.ImportedBy)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
