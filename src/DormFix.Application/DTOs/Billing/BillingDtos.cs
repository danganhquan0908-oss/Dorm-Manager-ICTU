using System.ComponentModel.DataAnnotations;
using DormFix.Application.Interfaces;
using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Billing;

public sealed record TariffTierStepDto(
    decimal UpToUnits,
    decimal UnitPrice);

public sealed record TariffTierScheduleDto(
    IReadOnlyList<TariffTierStepDto> ElectricTiers,
    IReadOnlyList<TariffTierStepDto> WaterTiers);

public sealed class UpsertUtilityTariffRequest
{
    [Required]
    public TariffPricingModel PricingModel { get; set; } = TariffPricingModel.FlatRate;

    [Required]
    public TariffTaxPolicy TaxPolicy { get; set; } = TariffTaxPolicy.VatIncluded;

    [Range(0, 100)]
    public decimal VatRatePercent { get; set; }

    [Range(0, 10_000_000)]
    public decimal ElectricRate { get; set; }

    [Range(0, 10_000_000)]
    public decimal WaterRate { get; set; }

    public TariffTierScheduleDto? TierSchedule { get; set; }

    [Required]
    public DateOnly EffectiveFrom { get; set; }

    public DateOnly? EffectiveTo { get; set; }

    public bool IsApproved { get; set; }

    [MaxLength(200)]
    public string? ApprovalReference { get; set; }
}

public sealed class UtilityTariffDto
{
    public Guid Id { get; set; }
    public TariffPricingModel PricingModel { get; set; }
    public TariffTaxPolicy TaxPolicy { get; set; }
    public decimal VatRatePercent { get; set; }
    public decimal ElectricRate { get; set; }
    public decimal WaterRate { get; set; }
    public TariffTierScheduleDto? TierSchedule { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsApproved { get; set; }
    public string? ApprovalReference { get; set; }
    public int? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

public sealed class RecordMeterReadingRequest
{
    [Required]
    public int RoomId { get; set; }

    [Range(1, 12)]
    public int PeriodMonth { get; set; }

    [Range(2020, 2100)]
    public int PeriodYear { get; set; }

    public int? ElectricOldIndex { get; set; }

    [Range(0, int.MaxValue)]
    public int ElectricNewIndex { get; set; }

    public int? WaterOldIndex { get; set; }

    [Range(0, int.MaxValue)]
    public int WaterNewIndex { get; set; }

    [MaxLength(50)]
    public string? ElectricMeterCode { get; set; }

    [MaxLength(50)]
    public string? WaterMeterCode { get; set; }

    [MaxLength(500)]
    public string? AdjustmentReason { get; set; }

    public bool IssueInvoiceImmediately { get; set; }

    public DateOnly? DueDate { get; set; }
}

public sealed class AdjustMeterReadingRequest
{
    [Range(0, int.MaxValue)]
    public int NewElectricIndex { get; set; }

    [Range(0, int.MaxValue)]
    public int NewWaterIndex { get; set; }

    [MaxLength(50)]
    public string? NewElectricMeterCode { get; set; }

    [MaxLength(50)]
    public string? NewWaterMeterCode { get; set; }

    [Required]
    [MaxLength(500)]
    public string Reason { get; set; } = string.Empty;
}

public sealed class IssueRoomBillRequest
{
    [Required]
    public int RoomId { get; set; }

    [Range(1, 12)]
    public int PeriodMonth { get; set; }

    [Range(2020, 2100)]
    public int PeriodYear { get; set; }

    [Required]
    public DateOnly DueDate { get; set; }
}

public sealed class UpdateBillDueDateRequest
{
    [Required]
    public DateOnly DueDate { get; set; }
}

public sealed class MeterReadingAdjustmentDto
{
    public Guid Id { get; set; }
    public int? PreviousElectricNewIndex { get; set; }
    public int? NewElectricIndex { get; set; }
    public int? PreviousWaterNewIndex { get; set; }
    public int? NewWaterIndex { get; set; }
    public string? PreviousElectricMeterCode { get; set; }
    public string? NewElectricMeterCode { get; set; }
    public string? PreviousWaterMeterCode { get; set; }
    public string? NewWaterMeterCode { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int AdjustedBy { get; set; }
    public DateTime AdjustedAt { get; set; }
}

public sealed class UtilityMeterRecordDto
{
    public Guid Id { get; set; }
    public int RoomId { get; set; }
    public string BuildingCode { get; set; } = string.Empty;
    public string RoomNumber { get; set; } = string.Empty;
    public int PeriodMonth { get; set; }
    public int PeriodYear { get; set; }
    public int ElectricOldIndex { get; set; }
    public int ElectricNewIndex { get; set; }
    public int WaterOldIndex { get; set; }
    public int WaterNewIndex { get; set; }
    public string? ElectricMeterCode { get; set; }
    public string? WaterMeterCode { get; set; }
    public int RecordedBy { get; set; }
    public DateTime RecordedAt { get; set; }
    public List<MeterReadingAdjustmentDto> Adjustments { get; set; } = [];
}

public sealed class UtilityBillReceiptDto
{
    public Guid TransactionId { get; set; }
    public string ReferenceCode { get; set; } = string.Empty;
    public long SePayTransactionId { get; set; }
    public string Gateway { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime PaidAt { get; set; }
    public string? PaidByStudentMssv { get; set; }
    public string PaidByDisplay { get; set; } = "Không xác định";
}

public sealed class RoomUtilityBillDto
{
    public Guid Id { get; set; }
    public int RoomId { get; set; }
    public string BuildingCode { get; set; } = string.Empty;
    public string BuildingName { get; set; } = string.Empty;
    public string RoomNumber { get; set; } = string.Empty;
    public int CurrentOccupancy { get; set; }
    public Guid UtilityMeterRecordId { get; set; }
    public int PeriodMonth { get; set; }
    public int PeriodYear { get; set; }
    public int ElectricOldIndex { get; set; }
    public int ElectricNewIndex { get; set; }
    public decimal ElectricConsumption { get; set; }
    public int WaterOldIndex { get; set; }
    public int WaterNewIndex { get; set; }
    public decimal WaterConsumption { get; set; }
    public string? ElectricMeterCode { get; set; }
    public string? WaterMeterCode { get; set; }
    public decimal ElectricAmount { get; set; }
    public decimal WaterAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string TariffBreakdownJson { get; set; } = string.Empty;
    public string SePayCode { get; set; } = string.Empty;
    public UtilityBillStatus Status { get; set; }
    public string StatusLabel => Status switch
    {
        UtilityBillStatus.Paid => "Đã thanh toán (PAID)",
        UtilityBillStatus.Overdue => "Quá hạn (OVERDUE)",
        _ => "Chưa thanh toán (UNPAID)"
    };
    public DateOnly DueDate { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public SePayQrPayload? QrPayload { get; set; }
    public UtilityBillReceiptDto? Receipt { get; set; }
}

public sealed class MeterRecordingOutcomeDto
{
    public UtilityMeterRecordDto MeterRecord { get; set; } = new();
    public RoomUtilityBillDto? Bill { get; set; }
}

public sealed class SePayWebhookPayload
{
    public long Id { get; set; }
    public string? Gateway { get; set; }
    public string? TransactionDate { get; set; }
    public string? AccountNumber { get; set; }
    public string? Code { get; set; }
    public string? Content { get; set; }
    public string? TransferType { get; set; }
    public decimal TransferAmount { get; set; }
    public decimal? Accumulated { get; set; }
    public string? SubAccount { get; set; }
    public string? ReferenceCode { get; set; }
    public string? Description { get; set; }
}

public sealed class SePayWebhookResultDto
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string TransactionType { get; set; } = string.Empty;
    public bool IsDuplicate { get; set; }
    public bool IsException { get; set; }
    public Guid? SettledBillId { get; set; }
    public Guid? SettledRenewalId { get; set; }
    public int? ExtendedContractId { get; set; }
    public Guid? ExceptionId { get; set; }
}

public sealed class PaymentExceptionDto
{
    public Guid Id { get; set; }
    public string? ReferenceCode { get; set; }
    public long? SePayTransactionId { get; set; }
    public string Gateway { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Content { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; }
    public PaymentExceptionStatus Status { get; set; }
    public PaymentExceptionRole AssignedRole { get; set; }
    public int? ResolvedBy { get; set; }
    public string? ResolvedByName { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionNote { get; set; }
}

public sealed class ResolvePaymentExceptionRequest
{
    [Required]
    public PaymentExceptionStatus Status { get; set; }

    [Required]
    [MaxLength(500)]
    public string ResolutionNote { get; set; } = string.Empty;

    public Guid? TargetBillId { get; set; }
}
