using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Incidents;
using DormFix.Application.DTOs.Notices;
using DormFix.Application.DTOs.Parking;

namespace DormFix.Application.Interfaces;

/// <summary>
/// Service abstraction for dispatching real-time notifications via SignalR.
/// Broadcasts to "Group_Warden", "Group_Parking", and individual "student_{code}" / "user_{id}" groups.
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
    /// Broadcasts room utility invoice settlement to active room occupants and Wardens after database commit.
    /// </summary>
    Task DispatchUtilityBillSettledAsync(RoomUtilityBillDto bill, IReadOnlyCollection<string> activeStudentCodes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Broadcasts MPS parking renewal settlement to the vehicle owner student and ParkingStaff after database commit.
    /// </summary>
    Task DispatchParkingRenewalSettledAsync(ParkingContractDto contract, ParkingRenewalRequestDto renewal, CancellationToken cancellationToken = default);

    /// <summary>
    /// Notifies ParkingStaff when a student submits a new vehicle registration or plate change request.
    /// </summary>
    Task DispatchVehicleChangeSubmittedAsync(VehicleChangeRequestDto changeRequest, CancellationToken cancellationToken = default);

    /// <summary>
    /// Notifies the student and ParkingStaff when a vehicle registration or plate change request is approved or rejected.
    /// </summary>
    Task DispatchVehicleChangeReviewedAsync(VehicleChangeRequestDto changeRequest, CancellationToken cancellationToken = default);

    /// <summary>
    /// Broadcasts an in-app SignalR operational notice update to connected sessions matching the notice's exclusive scope.
    /// Never uses push notifications (FCM/APNs) or push tokens (FR-024).
    /// </summary>
    Task DispatchOperationalNoticeChangedAsync(OperationalNoticeDto notice, string eventName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Generic notification dispatcher targeting a specific group or user channel.
    /// </summary>
    Task DispatchToGroupAsync(string groupName, string eventName, object payload, CancellationToken cancellationToken = default);
}
