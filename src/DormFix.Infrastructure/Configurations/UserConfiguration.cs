using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");

        builder.HasKey(u => u.Id);
        builder.Property(u => u.Id).ValueGeneratedOnAdd();

        builder.Property(u => u.StudentCode)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(u => u.FullName)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(u => u.PasswordHash)
            .IsRequired()
            .HasMaxLength(500);

        builder.Property(u => u.Role)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(u => u.Status)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(u => u.SecurityStamp)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(u => u.MustChangePassword)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(u => u.Email).HasMaxLength(100);
        builder.Property(u => u.Nationality).HasMaxLength(50);
        builder.Property(u => u.Phone).HasMaxLength(50);
        builder.Property(u => u.Cccd).HasMaxLength(50);
        builder.Property(u => u.Hometown).HasMaxLength(255);
        builder.Property(u => u.Ethnicity).HasMaxLength(50);
        builder.Property(u => u.ParentName).HasMaxLength(200);
        builder.Property(u => u.ParentPhone).HasMaxLength(50);
        builder.Property(u => u.Gender).HasConversion<int?>();
        builder.Property(u => u.DateOfBirth).HasColumnType("date");

        builder.HasIndex(u => u.StudentCode).IsUnique();

        builder.HasOne(u => u.Room)
            .WithMany(r => r.Users)
            .HasForeignKey(u => u.RoomId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.ReportedIncidents)
            .WithOne(i => i.Reporter)
            .HasForeignKey(i => i.ReporterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(u => u.HandledStatusLogs)
            .WithOne(l => l.Actor)
            .HasForeignKey(l => l.ActorId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(u => u.RoomAssignments)
            .WithOne(a => a.Student)
            .HasForeignKey(a => a.StudentMssv)
            .HasPrincipalKey(u => u.StudentCode)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(u => u.TriggeredSosAlerts)
            .WithOne(a => a.Student)
            .HasForeignKey(a => a.StudentMssv)
            .HasPrincipalKey(u => u.StudentCode)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
