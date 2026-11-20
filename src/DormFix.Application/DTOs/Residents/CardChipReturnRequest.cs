using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Residents;

public sealed class CardChipReturnRequest
{
    [Required]
    public bool? Returned { get; init; }

    [StringLength(500)]
    public string? Note { get; init; }
}
