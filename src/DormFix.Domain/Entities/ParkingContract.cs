namespace DormFix.Domain.Entities;

public class ParkingContract
{
    public int Id { get; set; }
    public int VehicleId { get; set; }
    public Vehicle? Vehicle { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public decimal MonthlyFee { get; set; }
    public string? SePayCode { get; set; }
    public string Status { get; set; } = "Active";
    public bool? CardChipReturned { get; set; }
    public DateTime? CardChipReturnedAt { get; set; }
    public int? CardChipReturnedBy { get; set; }
    public User? CardChipReturnedByUser { get; set; }
    public string? CardChipReturnNote { get; set; }
    public decimal? RefundAmount { get; set; }
    public DateTime? RefundedAt { get; set; }
    public int? RefundedBy { get; set; }
    public User? RefundedByUser { get; set; }
    public string? RefundNote { get; set; }
}
