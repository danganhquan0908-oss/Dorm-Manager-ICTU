using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Incidents;

public sealed class SosAlertDto
{
    public int Id { get; init; }
    public string StudentMssv { get; init; } = string.Empty;
    public string StudentName { get; init; } = string.Empty;
    public string? Phone { get; init; }
    public int? RoomId { get; init; }
    public string? BuildingCode { get; init; }
    public string? RoomNumber { get; init; }
    public SosType SosType { get; init; }
    public SosStatus Status { get; init; }
    public DateTime TriggeredAt { get; init; }
    public DateTime? DispatchedAt { get; init; }
    public DateTime? DeliveredAt { get; init; }
    public bool DeliveryPending { get; init; }
    public DateTime? AcknowledgedAt { get; init; }
    public DateTime? ResolvedAt { get; init; }
    public int TriggerCount { get; init; }
}
