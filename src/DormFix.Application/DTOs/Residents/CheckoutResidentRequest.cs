using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Residents;

public sealed class CheckoutResidentRequest
{
    [Required, StringLength(20, MinimumLength = 1)]
    public string StudentCode { get; set; } = string.Empty;
    public DateOnly? CheckoutDate { get; set; }
    [StringLength(1000)]
    public string? InspectionNote { get; set; }
}
