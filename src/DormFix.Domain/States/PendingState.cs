using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;

namespace DormFix.Domain.States;

/// <summary>
/// State guard when the report is Pending (Chờ tiếp nhận).
/// </summary>
public class PendingState : IReportState
{
    public static readonly PendingState Instance = new();

    public IncidentStatus Status => IncidentStatus.Pending;

    public bool CanTransitionTo(IncidentStatus nextStatus)
    {
        return nextStatus is IncidentStatus.Processing or IncidentStatus.Rejected;
    }

    public void Accept(IncidentReport report, int actorId, string? note = null)
    {
        report.TransitionTo(IncidentStatus.Processing, actorId, note ?? "Quản sinh đã tiếp nhận phiếu báo sự cố.");
    }

    public void StartProgress(IncidentReport report, int actorId, string? note = null)
    {
        report.TransitionTo(IncidentStatus.Processing, actorId, note ?? "Bắt đầu điều phối kỹ thuật xử lý sự cố.");
    }

    public void Complete(IncidentReport report, int actorId, string? note = null)
    {
        throw new DormFixDomainException("Không thể hoàn thành phiếu sự cố khi còn đang ở trạng thái Chờ tiếp nhận (Pending). Phiếu phải được tiếp nhận và xử lý trước.");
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
