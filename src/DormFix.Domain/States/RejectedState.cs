using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;

namespace DormFix.Domain.States;

/// <summary>
/// Terminal state guard when the report is Rejected (Từ chối).
/// </summary>
public class RejectedState : IReportState
{
    public static readonly RejectedState Instance = new();

    public IncidentStatus Status => IncidentStatus.Rejected;

    public bool CanTransitionTo(IncidentStatus nextStatus) => false;

    public void Accept(IncidentReport report, int actorId, string? note = null)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã bị Từ chối, không thể tiếp nhận lại trong luồng hiện tại.");
    }

    public void StartProgress(IncidentReport report, int actorId, string? note = null)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã bị Từ chối, không thể chuyển sang trạng thái đang xử lý.");
    }

    public void Complete(IncidentReport report, int actorId, string? note = null)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã bị Từ chối, không thể hoàn thành.");
    }

    public void Reject(IncidentReport report, int actorId, string reason)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã ở trạng thái Từ chối.");
    }
}
