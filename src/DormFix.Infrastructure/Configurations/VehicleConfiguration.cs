using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class VehicleConfiguration : IEntityTypeConfiguration<Vehicle>
{
    public void Configure(EntityTypeBuilder<Vehicle> builder)
    {
        builder.ToTable("vehicles");
        builder.HasKey(vehicle => vehicle.Id);
        builder.Property(vehicle => vehicle.StudentMssv).IsRequired().HasMaxLength(20);
        builder.Property(vehicle => vehicle.LicensePlate).IsRequired().HasMaxLength(30);
        builder.Property(vehicle => vehicle.VehicleType).IsRequired().HasMaxLength(50);
        builder.Property(vehicle => vehicle.RegistrationImageUrl).HasMaxLength(500);
        builder.Property(vehicle => vehicle.Status).IsRequired();
        builder.HasIndex(vehicle => vehicle.LicensePlate).IsUnique();
    }
}
