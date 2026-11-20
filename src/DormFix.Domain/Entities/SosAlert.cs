using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

public class SosAlert
{
    public int Id { get; set; }
    public string StudentMssv { get; set; } = string.Empty;
    public User? Student { get; set; }
    public int? RoomId { get; set; }
    public Room? Room { get; set; }
    public SosType SosType { get; set; }
    public SosStatus Status { get; set; } = SosStatus.Active;
    public DateTime TriggeredAt { get; set; } = DateTime.UtcNow;
    public DateTime? AcknowledgedAt { get; set; }
    public DateTime? DispatchedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public int? AcknowledgedBy { get; set; }
    public User? AcknowledgingWarden { get; set; }
    public string? HandledBy { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public DateTime? LastTriggeredAt { get; set; }
    public int TriggerCount { get; set; } = 1;
    public string? RequestDeduplicationKey { get; set; }
    public ICollection<ReportStatusLog> StatusLogs { get; set; } = new List<ReportStatusLog>();
}
