using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;

namespace DormFix.Domain.States;

/// <summary>
/// Terminal state guard when the report is Completed (Hoàn thành).
/// </summary>
public class CompletedState : IReportState
{
    public static readonly CompletedState Instance = new();

    public IncidentStatus Status => IncidentStatus.Completed;

    public bool CanTransitionTo(IncidentStatus nextStatus) => false;

    public void Accept(IncidentReport report, int actorId, string? note = null)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã Hoàn thành, không thể thực hiện tiếp nhận.");
    }

    public void StartProgress(IncidentReport report, int actorId, string? note = null)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã Hoàn thành, không thể chuyển sang trạng thái đang xử lý.");
    }

    public void Complete(IncidentReport report, int actorId, string? note = null)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã ở trạng thái Hoàn thành.");
    }

    public void Reject(IncidentReport report, int actorId, string reason)
    {
        throw new DormFixDomainException("Phiếu báo sự cố đã Hoàn thành, không thể từ chối.");
    }
}
