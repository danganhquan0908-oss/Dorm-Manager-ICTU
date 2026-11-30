using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Idempotent ledger entry recording a verified SePay bank webhook transaction.
/// </summary>
public class PaymentTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ReferenceCode { get; set; } = string.Empty;
    public long SePayTransactionId { get; set; }
    public string Gateway { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Content { get; set; } = string.Empty;
    public PaymentTransactionType TransactionType { get; set; }
    public Guid? RelatedId { get; set; }
    public DateTime TransactionDateUtc { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
