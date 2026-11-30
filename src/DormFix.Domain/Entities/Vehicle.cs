namespace DormFix.Domain.Entities;

public class Vehicle
{
    public int Id { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public string LicensePlate { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public string? RegistrationImageUrl { get; set; }
    public int Status { get; set; } = 1;
    public ICollection<ParkingContract> Contracts { get; set; } = new List<ParkingContract>();
    public ICollection<VehicleChangeRequest> ChangeRequests { get; set; } = new List<VehicleChangeRequest>();
}
