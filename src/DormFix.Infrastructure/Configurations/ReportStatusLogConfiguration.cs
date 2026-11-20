using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class ReportStatusLogConfiguration : IEntityTypeConfiguration<ReportStatusLog>
{
    public void Configure(EntityTypeBuilder<ReportStatusLog> builder)
    {
        builder.ToTable("report_status_logs");

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedOnAdd();

        builder.Property(l => l.FromStatus)
            .HasConversion<int?>();

        builder.Property(l => l.ToStatus)
            .HasConversion<int?>();

        builder.Property(l => l.FromPriority)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(l => l.ToPriority)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(l => l.Note)
            .HasMaxLength(1000);

        builder.Property(l => l.CreatedAt)
            .IsRequired();

        builder.HasOne(l => l.IncidentReport)
            .WithMany(i => i.StatusLogs)
            .HasForeignKey(l => l.ReportId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(l => l.SosAlert)
            .WithMany(a => a.StatusLogs)
            .HasForeignKey(l => l.SosAlertId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(l => l.Actor)
            .WithMany(u => u.HandledStatusLogs)
            .HasForeignKey(l => l.ActorId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(l => l.EventType).IsRequired().HasMaxLength(30);
        builder.Property(l => l.FieldName).HasMaxLength(50);
        builder.Property(l => l.OldValue).HasMaxLength(1000);
        builder.Property(l => l.NewValue).HasMaxLength(1000);
        builder.HasIndex(l => l.ReportId);
        builder.HasIndex(l => l.SosAlertId);
        builder.HasIndex(l => l.CreatedAt);
    }
}
