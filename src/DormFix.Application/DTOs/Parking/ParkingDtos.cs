using System.ComponentModel.DataAnnotations;
using DormFix.Application.Interfaces;
using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Parking;

public sealed class ParkingRenewalPolicyDto
{
    public Guid Id { get; set; }
    public int MaxRenewalMonths { get; set; }
    public MonthEndDateRule MonthEndRule { get; set; }
    public string MonthEndRuleLabel => MonthEndRule switch
    {
        MonthEndDateRule.RolloverToFirstOfNextMonth => "Chuyển sang mùng 1 tháng kế tiếp",
        _ => "Giữ ngày cuối cùng của tháng đích"
    };
    public decimal DefaultMonthlyFee { get; set; }
    public bool IsApproved { get; set; }
    public string? ApprovalReference { get; set; }
    public int? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; }
}

public sealed class UpsertParkingRenewalPolicyRequest
{
    [Range(1, 60)]
    public int MaxRenewalMonths { get; set; }

    [Required]
    public MonthEndDateRule MonthEndRule { get; set; } = MonthEndDateRule.ClampToEndOfTargetMonth;

    [Range(0, 10_000_000)]
    public decimal DefaultMonthlyFee { get; set; }

    public bool IsApproved { get; set; }

    [MaxLength(200)]
    public string? ApprovalReference { get; set; }
}

public sealed class VehicleDto
{
    public int Id { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public string LicensePlate { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public VehicleStatus Status { get; set; }
    public string StatusLabel => Status switch
    {
        VehicleStatus.Approved => "Đã duyệt",
        VehicleStatus.PendingChange => "Chờ duyệt đổi xe/biển số",
        VehicleStatus.Rejected => "Từ chối",
        _ => "Không xác định"
    };
    public string? RegistrationImageUrl { get; set; }
}

public sealed class ParkingContractDto
{
    public int Id { get; set; }
    public int VehicleId { get; set; }
    public string LicensePlate { get; set; } = string.Empty;
    public string VehicleType { get; set; } = string.Empty;
    public VehicleStatus VehicleStatus { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public string StudentFullName { get; set; } = string.Empty;
    public string? StudentPhone { get; set; }
    public string? BuildingCode { get; set; }
    public string? RoomNumber { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public decimal MonthlyFee { get; set; }
    public string SePayCode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string EffectiveStatus { get; set; } = string.Empty;
    public bool IsPassValid { get; set; }
    public string QrPassContent { get; set; } = string.Empty;
    public bool? CardChipReturned { get; set; }
    public DateTime? CardChipReturnedAt { get; set; }
    public string? CardChipReturnNote { get; set; }
    public decimal? RefundAmount { get; set; }
    public DateTime? RefundedAt { get; set; }
    public string? RefundNote { get; set; }
    public DateOnly? ExpiryReminderSentForEndDate { get; set; }
    public DateTime? ExpiryReminderSentAt { get; set; }
    public ParkingRenewalRequestDto? PendingRenewal { get; set; }
}

public sealed class VehicleChangeRequestDto
{
    public Guid Id { get; set; }
    public int VehicleId { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public string StudentFullName { get; set; } = string.Empty;
    public string? StudentPhone { get; set; }
    public string? BuildingCode { get; set; }
    public string? RoomNumber { get; set; }
    public VehicleChangeRequestType RequestType { get; set; }
    public string? PreviousLicensePlate { get; set; }
    public string ProposedLicensePlate { get; set; } = string.Empty;
    public string? ProposedVehicleType { get; set; }
    public string RegistrationImageUrl { get; set; } = string.Empty;
    public VehicleChangeRequestStatus Status { get; set; }
    public string StatusLabel => Status switch
    {
        VehicleChangeRequestStatus.Pending => "Chờ duyệt",
        VehicleChangeRequestStatus.Approved => "Đã duyệt",
        VehicleChangeRequestStatus.Rejected => "Từ chối",
        _ => "Không xác định"
    };
    public DateTime SubmittedAt { get; set; }
    public int? ReviewedBy { get; set; }
    public string? ReviewedByName { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
}

public sealed class ParkingRenewalReceiptDto
{
    public Guid TransactionId { get; set; }
    public string ReferenceCode { get; set; } = string.Empty;
    public long SePayTransactionId { get; set; }
    public string Gateway { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime PaidAt { get; set; }
}

public sealed class ParkingRenewalRequestDto
{
    public Guid Id { get; set; }
    public int ParkingContractId { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public string LicensePlate { get; set; } = string.Empty;
    public int Months { get; set; }
    public decimal MonthlyFee { get; set; }
    public decimal ExpectedAmount { get; set; }
    public string SePayCode { get; set; } = string.Empty;
    public ParkingRenewalStatus Status { get; set; }
    public string StatusLabel => Status switch
    {
        ParkingRenewalStatus.PendingPayment => "Chờ thanh toán VietQR",
        ParkingRenewalStatus.Paid => "Đã thanh toán & gia hạn",
        ParkingRenewalStatus.Cancelled => "Đã hủy",
        _ => "Không xác định"
    };
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateOnly? PreviousEndDate { get; set; }
    public DateOnly? NewEndDate { get; set; }
    public SePayQrPayload? QrPayload { get; set; }
    public ParkingRenewalReceiptDto? Receipt { get; set; }
}

public sealed class ParkingRefundDto
{
    public Guid Id { get; set; }
    public int ParkingContractId { get; set; }
    public decimal Amount { get; set; }
    public DateTime CardReturnedAt { get; set; }
    public DateTime RefundedAt { get; set; }
    public int RefundedBy { get; set; }
    public string? RefundedByName { get; set; }
    public string? CardReturnNote { get; set; }
    public string? RefundNote { get; set; }
}

public sealed class StudentParkingOverviewDto
{
    public string StudentMssv { get; set; } = string.Empty;
    public string StudentFullName { get; set; } = string.Empty;
    public string? BuildingCode { get; set; }
    public string? RoomNumber { get; set; }
    public bool IsMpsPaymentConfigured { get; set; }
    public ParkingRenewalPolicyDto? ApprovedPolicy { get; set; }
    public List<VehicleDto> Vehicles { get; set; } = [];
    public List<ParkingContractDto> Contracts { get; set; } = [];
    public List<VehicleChangeRequestDto> ChangeRequests { get; set; } = [];
    public List<ParkingRenewalRequestDto> RenewalHistory { get; set; } = [];
}

public sealed class SubmitVehicleRegistrationRequest
{
    [Required]
    [MaxLength(30)]
    public string LicensePlate { get; set; } = string.Empty;

    [Required]
    [MaxLength(50)]
    public string VehicleType { get; set; } = string.Empty;

    [MaxLength(500)]
    public string? RegistrationImageUrl { get; set; }
}

public sealed class SubmitPlateChangeRequest
{
    [Required]
    [MaxLength(30)]
    public string ProposedLicensePlate { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? ProposedVehicleType { get; set; }

    [MaxLength(500)]
    public string? RegistrationImageUrl { get; set; }
}

public sealed class ReviewVehicleChangeRequest
{
    public bool Approve { get; set; }

    [MaxLength(500)]
    public string? ReviewNote { get; set; }

    /// <summary>
    /// Optional monthly fee when approving an initial vehicle registration to simultaneously open a contract.
    /// </summary>
    [Range(0, 10_000_000)]
    public decimal? InitialMonthlyFee { get; set; }

    public DateOnly? InitialEndDate { get; set; }
}

public sealed class CreateParkingContractRequest
{
    [Required]
    public int VehicleId { get; set; }

    [Required]
    public DateOnly StartDate { get; set; }

    [Required]
    public DateOnly EndDate { get; set; }

    [Range(1, 10_000_000)]
    public decimal MonthlyFee { get; set; }
}

public sealed class CreateParkingRenewalRequest
{
    [Range(1, 60)]
    public int Months { get; set; }

    /// <summary>
    /// When true (default), cancels any prior unpaid pending renewal on the same contract before creating the new one.
    /// </summary>
    public bool ReplaceExistingPending { get; set; } = true;
}

public sealed class ParkingRenewalSettledNotificationDto
{
    public ParkingContractDto Contract { get; set; } = new();
    public ParkingRenewalRequestDto Renewal { get; set; } = new();
}

public sealed class ParkingExpiryReminderBatchResultDto
{
    public DateOnly TargetEndDate { get; set; }
    public int EligibleCount { get; set; }
    public int SentCount { get; set; }
    public int FailedCount { get; set; }
    public List<int> SentContractIds { get; set; } = [];
    public List<int> FailedContractIds { get; set; } = [];
}
