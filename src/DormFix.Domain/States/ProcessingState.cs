using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;

namespace DormFix.Domain.States;

/// <summary>
/// State guard when the report is Processing (Đang xử lý).
/// </summary>
public class ProcessingState : IReportState
{
    public static readonly ProcessingState Instance = new();

    public IncidentStatus Status => IncidentStatus.Processing;

    public bool CanTransitionTo(IncidentStatus nextStatus)
    {
        return nextStatus is IncidentStatus.Completed or IncidentStatus.Rejected;
    }

    public void Accept(IncidentReport report, int actorId, string? note = null)
    {
        // Already accepted and processing. Add note if provided.
        if (!string.IsNullOrWhiteSpace(note))
        {
            report.AddLog(actorId, IncidentStatus.Processing, IncidentStatus.Processing, report.FinalPriority, report.FinalPriority, note);
        }
    }

    public void StartProgress(IncidentReport report, int actorId, string? note = null)
    {
        // Already processing. Add note if provided.
        if (!string.IsNullOrWhiteSpace(note))
        {
            report.AddLog(actorId, IncidentStatus.Processing, IncidentStatus.Processing, report.FinalPriority, report.FinalPriority, note);
        }
    }

    public void Complete(IncidentReport report, int actorId, string? note = null)
    {
        report.TransitionTo(IncidentStatus.Completed, actorId, note ?? "Sự cố đã được kỹ thuật xử lý và khắc phục hoàn tất.");
    }

    public void Reject(IncidentReport report, int actorId, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Lý do từ chối phiếu báo sự cố không được để trống.", nameof(reason));
        }

        report.TransitionTo(IncidentStatus.Rejected, actorId, reason);
    }
}
