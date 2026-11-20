using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Data transfer object for audit log entries.
/// </summary>
public class ReportStatusLogDto
{
    public int Id { get; set; }
    public int ActorId { get; set; }
    public string? ActorName { get; set; }
    public IncidentStatus? FromStatus { get; set; }
    public IncidentStatus? ToStatus { get; set; }
    public PriorityLevel FromPriority { get; set; }
    public PriorityLevel ToPriority { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
}
