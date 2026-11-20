using DormFix.Application.DTOs.Incidents;

namespace DormFix.Application.Interfaces;

/// <summary>
/// Service abstraction for dispatching real-time notifications via SignalR.
/// Broadcasts to "wardens" group and individual "user_{id}" groups.
/// </summary>
public interface INotificationDispatcher
{
    /// <summary>
    /// Notifies all wardens that a new incident report has been submitted.
    /// </summary>
    Task DispatchIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default);

    /// <summary>
    /// Notifies the reporting student ("user_{id}") and wardens ("wardens") of a status change.
    /// </summary>
    Task DispatchIncidentStatusChangedAsync(IncidentDto incident, string? note = null, CancellationToken cancellationToken = default);

    Task DispatchSosAlertAsync(SosAlertDto alert, CancellationToken cancellationToken = default);

    Task DispatchSosAlertStatusChangedAsync(SosAlertDto alert, CancellationToken cancellationToken = default);

    /// <summary>
    /// Generic notification dispatcher targeting a specific group or user channel.
    /// </summary>
    Task DispatchToGroupAsync(string groupName, string eventName, object payload, CancellationToken cancellationToken = default);
}
