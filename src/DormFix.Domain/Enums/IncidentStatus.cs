namespace DormFix.Domain.Enums;

/// <summary>
/// 4-step lifecycle statuses for incident reports in the DormFix system:
/// 1: Pending, 2: InProgress, 3: Fixed, 4: Closed.
/// </summary>
public enum IncidentStatus
{
    Pending = 1,
    InProgress = 2,
    Processing = InProgress,
    Fixed = 3,
    Completed = Fixed,
    Closed = 4,
    Rejected = 5
}
