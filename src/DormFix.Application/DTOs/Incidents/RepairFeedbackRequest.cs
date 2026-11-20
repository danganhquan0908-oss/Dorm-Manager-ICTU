using System.ComponentModel.DataAnnotations;

namespace DormFix.Application.DTOs.Incidents;

public sealed class RepairFeedbackRequest
{
    public bool Accepted { get; set; }

    [StringLength(500, ErrorMessage = "Phản hồi tối đa 500 ký tự.")]
    public string? Feedback { get; set; }
}
