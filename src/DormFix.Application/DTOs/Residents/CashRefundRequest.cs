using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Residents;

public sealed class CashRefundRequest
{
    [Range(typeof(decimal), "0.01", "1000000000")]
    public decimal Amount { get; init; }

    [StringLength(500)]
    public string? Note { get; init; }
}
