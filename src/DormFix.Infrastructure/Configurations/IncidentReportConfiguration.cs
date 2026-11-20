using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class IncidentReportConfiguration : IEntityTypeConfiguration<IncidentReport>
{
    public void Configure(EntityTypeBuilder<IncidentReport> builder)
    {
        builder.ToTable("incident_reports");

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedOnAdd();

        builder.Property(i => i.TicketCode)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(i => i.Description)
            .IsRequired()
            .HasMaxLength(1000);

        builder.Property(i => i.PreferredTimeSlot)
            .HasMaxLength(100);

        builder.Property(i => i.ContractorName).HasMaxLength(100);
        builder.Property(i => i.TechnicianNote).HasMaxLength(500);
        builder.Property(i => i.StudentFeedback).HasMaxLength(500);
        builder.Property(i => i.ImageSizeBytes);

        builder.Property(i => i.AutoPriority)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(i => i.FinalPriority)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(i => i.Status)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(i => i.IsEmergency)
            .IsRequired()
            .HasDefaultValue(false);

        // Optimistic concurrency token
        builder.Property(i => i.RowVersion)
            .IsRequired()
            .IsConcurrencyToken()
            .HasMaxLength(16)
            .ValueGeneratedNever();

        builder.Property(i => i.CreatedAt)
            .IsRequired();

        // Indexes
        builder.HasIndex(i => i.TicketCode).IsUnique();
        builder.HasIndex(i => i.Status);
        builder.HasIndex(i => i.FinalPriority);
        builder.HasIndex(i => i.IsEmergency);
        builder.HasIndex(i => i.CreatedAt);
        builder.HasIndex(i => new { i.RoomId, i.Status });
        builder.HasIndex(i => new { i.ReporterId, i.Status });

        // Relationships
        builder.HasOne(i => i.Room)
            .WithMany(r => r.IncidentReports)
            .HasForeignKey(i => i.RoomId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(i => i.Reporter)
            .WithMany(u => u.ReportedIncidents)
            .HasForeignKey(i => i.ReporterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(i => i.Category)
            .WithMany(c => c.IncidentReports)
            .HasForeignKey(i => i.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(i => i.MergedInto)
            .WithMany()
            .HasForeignKey(i => i.MergedIntoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(i => i.Attachments)
            .WithOne(a => a.IncidentReport)
            .HasForeignKey(a => a.ReportId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(i => i.StatusLogs)
            .WithOne(l => l.IncidentReport)
            .HasForeignKey(l => l.ReportId)
            .OnDelete(DeleteBehavior.Cascade);

        // Ignore unmapped domain state machine property
        builder.Ignore(i => i.CurrentState);
    }
}
