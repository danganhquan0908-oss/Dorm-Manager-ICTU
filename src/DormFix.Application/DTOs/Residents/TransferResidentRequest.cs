using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Residents;

public sealed class TransferResidentRequest
{
    [Required, StringLength(20, MinimumLength = 1)]
    public string StudentCode { get; set; } = string.Empty;
    [Range(1, int.MaxValue)]
    public int TargetRoomId { get; set; }
    [StringLength(500)]
    public string? Reason { get; set; }
}
