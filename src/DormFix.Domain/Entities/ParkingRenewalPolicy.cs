using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Warden/MPS-approved renewal policy governing maximum selectable renewal months and month-end date arithmetic.
/// Renewals and QR generation remain blocked until an approved policy is stored.
/// </summary>
public class ParkingRenewalPolicy
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int MaxRenewalMonths { get; set; }
    public MonthEndDateRule MonthEndRule { get; set; } = MonthEndDateRule.ClampToEndOfTargetMonth;
    public decimal DefaultMonthlyFee { get; set; }
    public bool IsApproved { get; set; }
    public string? ApprovalReference { get; set; }
    public int? ApprovedBy { get; set; }
    public User? ApprovedByUser { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
