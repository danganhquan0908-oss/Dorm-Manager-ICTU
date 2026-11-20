using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;

namespace DormFix.Domain.States;

public sealed class ClosedState : IReportState
{
    public static readonly ClosedState Instance = new();
    public IncidentStatus Status => IncidentStatus.Closed;
    public bool CanTransitionTo(IncidentStatus nextStatus) => false;

    public void Accept(IncidentReport report, int actorId, string? note = null) =>
        throw new DormFixDomainException("Phiếu đã đóng và không thể tiếp nhận lại.");

    public void StartProgress(IncidentReport report, int actorId, string? note = null) =>
        throw new DormFixDomainException("Phiếu đã đóng và không thể sửa lại.");

    public void Complete(IncidentReport report, int actorId, string? note = null) =>
        throw new DormFixDomainException("Phiếu đã đóng.");

    public void Reject(IncidentReport report, int actorId, string reason) =>
        throw new DormFixDomainException("Phiếu đã đóng.");
}
