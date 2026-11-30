using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Parking;

/// <summary>
/// Role-safe vehicle and residency lookup projection returned to ParkingStaff (FR-002, FR-013, T057).
/// Intentionally excludes KTX utility bills, incident reports, SOS records, and non-parking personal documents.
/// </summary>
public sealed class VehicleLookupDto
{
    public int VehicleId { get; set; }
    public string LicensePlate { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public VehicleStatus VehicleStatus { get; set; }
    public string? RegistrationImageUrl { get; set; }

    public string StudentMssv { get; set; } = string.Empty;
    public string StudentFullName { get; set; } = string.Empty;
    public string? StudentPhone { get; set; }
    public string? StudentEmail { get; set; }
    public string ResidencyStatus { get; set; } = string.Empty;
    public string? BuildingCode { get; set; }
    public string? RoomNumber { get; set; }

    public ParkingContractSummaryDto? ActiveContract { get; set; }
    public List<VehicleChangeRequestDto> RecentChangeRequests { get; set; } = [];
}

public sealed class ParkingContractSummaryDto
{
    public int ContractId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public decimal MonthlyFee { get; set; }
    public string? SePayCode { get; set; }
    public string EffectiveStatus { get; set; } = string.Empty;
    public bool IsValidPass { get; set; }
    public bool? CardChipReturned { get; set; }
    public DateTime? CardChipReturnedAt { get; set; }
    public decimal? RefundAmount { get; set; }
    public DateTime? RefundedAt { get; set; }
}
