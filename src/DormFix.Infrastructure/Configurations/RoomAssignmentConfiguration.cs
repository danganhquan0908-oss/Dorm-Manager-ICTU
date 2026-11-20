using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class RoomAssignmentConfiguration : IEntityTypeConfiguration<RoomAssignment>
{
    public void Configure(EntityTypeBuilder<RoomAssignment> builder)
    {
        builder.ToTable("room_assignments");
        builder.HasKey(assignment => assignment.Id);
        builder.Property(assignment => assignment.Id).ValueGeneratedNever();
        builder.Property(assignment => assignment.StudentMssv).IsRequired().HasMaxLength(20);
        builder.Property(assignment => assignment.StartDate).HasColumnType("date").IsRequired();
        builder.Property(assignment => assignment.EndDate).HasColumnType("date");
        builder.Property(assignment => assignment.Status).HasConversion<int>().IsRequired();
        builder.Property(assignment => assignment.CheckoutInspectionNote).HasMaxLength(1000);
        builder.HasIndex(assignment => assignment.StudentMssv)
            .IsUnique()
            .HasFilter("[Status] = 1");
        builder.HasIndex(assignment => new { assignment.RoomId, assignment.Status });
    }
}
