using DormFix.Domain.Enums;

namespace DormFix.Domain.States;

/// <summary>
/// Factory to resolve the appropriate IReportState implementation for a given IncidentStatus.
/// </summary>
public static class ReportStateFactory
{
    public static IReportState GetState(IncidentStatus status) => status switch
    {
        IncidentStatus.Pending => PendingState.Instance,
        IncidentStatus.Processing => ProcessingState.Instance,
        IncidentStatus.Completed => CompletedState.Instance,
        IncidentStatus.Rejected => RejectedState.Instance,
        IncidentStatus.Closed => ClosedState.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Trạng thái sự cố không hợp lệ.")
    };
}
