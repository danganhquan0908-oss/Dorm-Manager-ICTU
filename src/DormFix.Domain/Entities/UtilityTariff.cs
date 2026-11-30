using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Approved electricity and water tariff policy governing room utility invoice calculation.
/// </summary>
public class UtilityTariff
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TariffPricingModel PricingModel { get; set; } = TariffPricingModel.FlatRate;
    public TariffTaxPolicy TaxPolicy { get; set; } = TariffTaxPolicy.VatIncluded;
    public decimal VatRatePercent { get; set; }
    public decimal ElectricRate { get; set; }
    public decimal WaterRate { get; set; }
    public string? TierScheduleJson { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public bool IsApproved { get; set; }
    public string? ApprovalReference { get; set; }
    public int? ApprovedBy { get; set; }
    public User? Approver { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
