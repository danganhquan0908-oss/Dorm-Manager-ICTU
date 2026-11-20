using System.ComponentModel.DataAnnotations;
using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Request payload for warden to update an incident report's lifecycle status.
/// </summary>
public class UpdateIncidentStatusRequest
{
    [Required(ErrorMessage = "Trạng thái mới không được để trống.")]
    public IncidentStatus NewStatus { get; set; }

    /// <summary>
    /// Mandatory when NewStatus is Rejected.
    /// </summary>
    public string? RejectionReason { get; set; }

    /// <summary>
    /// Optional note or appointment schedule for student (e.g., 'Thợ điện lên kiểm tra lúc 15h').
    /// </summary>
    public string? Note { get; set; }

    [StringLength(100)]
    public string? ContractorName { get; set; }

    [StringLength(500)]
    public string? TechnicianNote { get; set; }

    public DateTime? ScheduledDate { get; set; }

    /// <summary>
    /// Base64-encoded concurrency token to detect conflicting simultaneous updates.
    /// </summary>
    [Required(ErrorMessage = "RowVersion concurrency token không được để trống.")]
    public string RowVersion { get; set; } = string.Empty;
}
