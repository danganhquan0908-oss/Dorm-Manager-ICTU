using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

public class VehicleChangeRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public VehicleChangeRequestType RequestType { get; set; } = VehicleChangeRequestType.PlateChange;
    public string? PreviousLicensePlate { get; set; }
    public string ProposedLicensePlate { get; set; } = string.Empty;
    public string? ProposedVehicleType { get; set; }
    public string RegistrationImageUrl { get; set; } = string.Empty;
    public string? StorageKey { get; set; }
    public string? MediaType { get; set; }
    public VehicleChangeRequestStatus Status { get; set; } = VehicleChangeRequestStatus.Pending;
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;
    public int? ReviewedBy { get; set; }
    public User? Reviewer { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
}
