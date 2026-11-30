namespace DormFix.Domain.Entities;

public class ParkingRefund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int ParkingContractId { get; set; }
    public ParkingContract? ParkingContract { get; set; }
    public decimal Amount { get; set; }
    public DateTime CardReturnedAt { get; set; }
    public DateTime RefundedAt { get; set; } = DateTime.UtcNow;
    public int RefundedBy { get; set; }
    public User? RefundedByUser { get; set; }
    public string? CardReturnNote { get; set; }
    public string? RefundNote { get; set; }
}
