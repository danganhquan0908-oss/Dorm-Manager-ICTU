using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Audit trail log tracking status transitions, priority overrides, and technician appointment notes.
/// </summary>
public class ReportStatusLog
{
    public int Id { get; set; }
    public int? ReportId { get; set; }
    public IncidentReport? IncidentReport { get; set; }

    public int ActorId { get; set; }
    public User? Actor { get; set; }
    public int? SosAlertId { get; set; }
    public SosAlert? SosAlert { get; set; }

    public IncidentStatus? FromStatus { get; set; }
    public IncidentStatus? ToStatus { get; set; }

    public PriorityLevel FromPriority { get; set; }
    public PriorityLevel ToPriority { get; set; }

    public string? Note { get; set; }
    public string EventType { get; set; } = "STATUS";
    public string? FieldName { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
