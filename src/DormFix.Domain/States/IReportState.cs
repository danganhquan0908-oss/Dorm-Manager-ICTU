using DormFix.Domain.Entities;
using DormFix.Domain.Enums;

namespace DormFix.Domain.States;

/// <summary>
/// State pattern interface defining behavior and transition guards for IncidentReport lifecycle states.
/// </summary>
public interface IReportState
{
    /// <summary>
    /// Current incident status managed by this state guard.
    /// </summary>
    IncidentStatus Status { get; }

    /// <summary>
    /// Evaluates whether the incident can transition to the specified target status.
    /// </summary>
    bool CanTransitionTo(IncidentStatus nextStatus);

    /// <summary>
    /// Accepts the report, transitioning from Pending to Processing.
    /// </summary>
    void Accept(IncidentReport report, int actorId, string? note = null);

    /// <summary>
    /// Starts technician progress on the report, ensuring status is Processing.
    /// </summary>
    void StartProgress(IncidentReport report, int actorId, string? note = null);

    /// <summary>
    /// Marks the report as completed after repair.
    /// </summary>
    void Complete(IncidentReport report, int actorId, string? note = null);

    /// <summary>
    /// Rejects the report with a mandatory reason.
    /// </summary>
    void Reject(IncidentReport report, int actorId, string reason);
}
