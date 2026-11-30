using DormFix.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DormFix.Infrastructure.Configurations;

public class VehicleChangeRequestConfiguration : IEntityTypeConfiguration<VehicleChangeRequest>
{
    public void Configure(EntityTypeBuilder<VehicleChangeRequest> builder)
    {
        builder.ToTable("vehicle_change_requests");
        builder.HasKey(request => request.Id);
        builder.Property(request => request.StudentMssv).IsRequired().HasMaxLength(20);
        builder.Property(request => request.RequestType).HasConversion<int>().IsRequired();
        builder.Property(request => request.PreviousLicensePlate).HasMaxLength(20);
        builder.Property(request => request.ProposedLicensePlate).IsRequired().HasMaxLength(20);
        builder.Property(request => request.ProposedVehicleType).HasMaxLength(50);
        builder.Property(request => request.RegistrationImageUrl).IsRequired().HasMaxLength(500);
        builder.Property(request => request.StorageKey).HasMaxLength(500);
        builder.Property(request => request.MediaType).HasMaxLength(100);
        builder.Property(request => request.Status).HasConversion<int>().IsRequired();
        builder.Property(request => request.SubmittedAt).IsRequired();
        builder.Property(request => request.ReviewNote).HasMaxLength(500);

        builder.HasOne(request => request.Vehicle)
            .WithMany(vehicle => vehicle.ChangeRequests)
            .HasForeignKey(request => request.VehicleId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(request => request.Reviewer)
            .WithMany()
            .HasForeignKey(request => request.ReviewedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(request => new { request.Status, request.SubmittedAt });
        builder.HasIndex(request => request.StudentMssv);
        builder.HasIndex(request => new { request.VehicleId, request.Status });
    }
}
