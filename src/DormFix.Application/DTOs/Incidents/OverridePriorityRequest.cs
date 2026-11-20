using System.ComponentModel.DataAnnotations;
using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Request payload for warden to manually override the priority of a report.
/// </summary>
public class OverridePriorityRequest
{
    [Required(ErrorMessage = "Mức độ ưu tiên mới không được để trống.")]
    public PriorityLevel NewPriority { get; set; }

    public string? Reason { get; set; }
}
