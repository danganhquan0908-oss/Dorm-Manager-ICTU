using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class RoomConfiguration : IEntityTypeConfiguration<Room>
{
    public void Configure(EntityTypeBuilder<Room> builder)
    {
        builder.ToTable("rooms");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedOnAdd();

        builder.Property(r => r.RoomNumber)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(r => r.Floor)
            .IsRequired();

        builder.Property(r => r.Capacity)
            .IsRequired()
            .HasDefaultValue(4);

        builder.Property(r => r.CurrentOccupancy)
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(r => r.HasAirConditioner)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(r => r.HasWaterHeater)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(r => r.ConfiguredStatus)
            .HasConversion<int?>();

        builder.Property(r => r.QrToken)
            .HasMaxLength(255);

        builder.HasIndex(r => new { r.BuildingId, r.RoomNumber }).IsUnique();

        builder.HasOne(r => r.Building)
            .WithMany(b => b.Rooms)
            .HasForeignKey(r => r.BuildingId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(r => r.Users)
            .WithOne(u => u.Room)
            .HasForeignKey(u => u.RoomId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(r => r.IncidentReports)
            .WithOne(i => i.Room)
            .HasForeignKey(i => i.RoomId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(r => r.Assignments)
            .WithOne(a => a.Room)
            .HasForeignKey(a => a.RoomId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
