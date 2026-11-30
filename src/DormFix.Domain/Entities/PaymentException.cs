using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Unmatched, mismatched-amount, or invalid-memo SePay transfer queued for role-scoped manual review.
/// </summary>
public class PaymentException
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? ReferenceCode { get; set; }
    public long? SePayTransactionId { get; set; }
    public string Gateway { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Content { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    public PaymentExceptionStatus Status { get; set; } = PaymentExceptionStatus.PendingReview;
    public PaymentExceptionRole AssignedRole { get; set; } = PaymentExceptionRole.SuperAdmin;
    public int? ResolvedBy { get; set; }
    public User? Resolver { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionNote { get; set; }
}
