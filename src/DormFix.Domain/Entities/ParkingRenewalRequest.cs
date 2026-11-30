using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

public class ParkingRenewalRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int ParkingContractId { get; set; }
    public ParkingContract? ParkingContract { get; set; }
    public int Months { get; set; }
    public decimal ExpectedAmount { get; set; }
    public string SePayCode { get; set; } = string.Empty;
    public ParkingRenewalStatus Status { get; set; } = ParkingRenewalStatus.PendingPayment;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? PaidAt { get; set; }
    public Guid? PaymentTransactionId { get; set; }
    public PaymentTransaction? PaymentTransaction { get; set; }
    public DateOnly? PreviousEndDate { get; set; }
    public DateOnly? NewEndDate { get; set; }
}
