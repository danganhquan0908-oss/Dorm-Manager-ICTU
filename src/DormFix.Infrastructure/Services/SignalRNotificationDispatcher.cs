using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Incidents;
using DormFix.Application.DTOs.Notices;
using DormFix.Application.DTOs.Parking;
using DormFix.Application.Interfaces;
using DormFix.Infrastructure.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace DormFix.Infrastructure.Services;

/// <summary>
/// Implements INotificationDispatcher to broadcast real-time incident updates via SignalR.
/// </summary>
public class SignalRNotificationDispatcher : INotificationDispatcher
{
    private readonly IHubContext<IncidentHub> _hubContext;
    private readonly ILogger<SignalRNotificationDispatcher> _logger;
    private readonly WardenConnectionRegistry _wardenConnections;

    public SignalRNotificationDispatcher(
        IHubContext<IncidentHub> hubContext,
        ILogger<SignalRNotificationDispatcher> logger,
        WardenConnectionRegistry wardenConnections)
    {
        _hubContext = hubContext ?? throw new ArgumentNullException(nameof(hubContext));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _wardenConnections = wardenConnections ?? throw new ArgumentNullException(nameof(wardenConnections));
    }

    public async Task DispatchIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incident);

        try
        {
            // Notify wardens dashboard to prepend new ticket or update Kanban
            await _hubContext.Clients.Group(IncidentHub.WardensGroup)
                .SendAsync("IncidentCreated", incident, cancellationToken);

            // Notify the student's personal channel
            if (!string.IsNullOrWhiteSpace(incident.ReporterStudentCode))
            {
                await _hubContext.Clients.Group(IncidentHub.GetStudentGroup(incident.ReporterStudentCode))
                    .SendAsync("IncidentCreated", incident, cancellationToken);
            }

            _logger.LogInformation("Dispatched IncidentCreated event for ticket {TicketCode} to wardens and student {StudentCode}",
                incident.TicketCode, incident.ReporterStudentCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to dispatch IncidentCreated for ticket {TicketCode}", incident.TicketCode);
        }
    }

    public async Task DispatchIncidentStatusChangedAsync(IncidentDto incident, string? note = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incident);

        try
        {
            var payload = new
            {
                Incident = incident,
                Note = note,
                Status = incident.Status,
                StatusLabel = incident.StatusLabel,
                Timestamp = DateTime.UtcNow
            };

            // Notify student's 4-step progress tracker
            if (!string.IsNullOrWhiteSpace(incident.ReporterStudentCode))
            {
                await _hubContext.Clients.Group(IncidentHub.GetStudentGroup(incident.ReporterStudentCode))
                    .SendAsync("IncidentStatusChanged", payload, cancellationToken);
            }

            // Notify all wardens to synchronize Kanban board
            await _hubContext.Clients.Group(IncidentHub.WardensGroup)
                .SendAsync("IncidentStatusChanged", payload, cancellationToken);

            _logger.LogInformation("Dispatched IncidentStatusChanged for ticket {TicketCode} (Status: {Status})",
                incident.TicketCode, incident.Status);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to dispatch IncidentStatusChanged for ticket {TicketCode}", incident.TicketCode);
        }
    }

    public async Task DispatchSosAlertAsync(SosAlertDto alert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            if (!_wardenConnections.HasConnectedWardens)
                throw new InvalidOperationException("Không có dashboard Quản sinh nào đang kết nối SignalR.");
            await _hubContext.Clients.Group(IncidentHub.WardensGroup)
                .SendAsync("SosAlertReceived", alert, cancellationToken);
            _logger.LogInformation("SOS {SosId} SignalR dispatch completed in {ElapsedMilliseconds} ms.",
                alert.Id, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "SOS {SosId} was persisted but SignalR dispatch failed.", alert.Id);
            throw;
        }
    }

    public async Task DispatchSosAlertStatusChangedAsync(SosAlertDto alert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        try
        {
            await _hubContext.Clients.Group(IncidentHub.WardensGroup)
                .SendAsync("SosAlertStatusChanged", alert, cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "SOS {SosId} status was persisted but SignalR dispatch failed.", alert.Id);
        }
    }

    public async Task DispatchUtilityBillSettledAsync(RoomUtilityBillDto bill, IReadOnlyCollection<string> activeStudentCodes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bill);
        try
        {
            await _hubContext.Clients.Group(IncidentHub.WardensGroup)
                .SendAsync("UtilityBillSettled", bill, cancellationToken);

            if (!string.IsNullOrWhiteSpace(bill.BuildingCode) && !string.IsNullOrWhiteSpace(bill.RoomNumber))
            {
                await _hubContext.Clients.Group(IncidentHub.GetRoomGroup(bill.BuildingCode, bill.RoomNumber))
                    .SendAsync("UtilityBillSettled", bill, cancellationToken);
            }

            foreach (var studentCode in activeStudentCodes.Where(code => !string.IsNullOrWhiteSpace(code)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await _hubContext.Clients.Group(IncidentHub.GetStudentGroup(studentCode))
                    .SendAsync("UtilityBillSettled", bill, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Utility bill {BillId} was settled but SignalR broadcast failed.", bill.Id);
        }
    }

    public async Task DispatchParkingRenewalSettledAsync(ParkingContractDto contract, ParkingRenewalRequestDto renewal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(renewal);

        try
        {
            var payload = new ParkingRenewalSettledNotificationDto
            {
                Contract = contract,
                Renewal = renewal
            };

            await _hubContext.Clients.Group(IncidentHub.ParkingStaffGroup)
                .SendAsync("ParkingRenewalSettled", payload, cancellationToken);

            if (!string.IsNullOrWhiteSpace(contract.StudentMssv))
            {
                await _hubContext.Clients.Group(IncidentHub.GetStudentGroup(contract.StudentMssv))
                    .SendAsync("ParkingRenewalSettled", payload, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Parking renewal {RenewalId} was settled but SignalR broadcast failed.", renewal.Id);
        }
    }

    public async Task DispatchVehicleChangeSubmittedAsync(VehicleChangeRequestDto changeRequest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changeRequest);
        try
        {
            await _hubContext.Clients.Group(IncidentHub.ParkingStaffGroup)
                .SendAsync("VehicleChangeSubmitted", changeRequest, cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Vehicle change request {RequestId} was persisted but SignalR broadcast failed.", changeRequest.Id);
        }
    }

    public async Task DispatchVehicleChangeReviewedAsync(VehicleChangeRequestDto changeRequest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changeRequest);
        try
        {
            await _hubContext.Clients.Group(IncidentHub.ParkingStaffGroup)
                .SendAsync("VehicleChangeReviewed", changeRequest, cancellationToken);

            if (!string.IsNullOrWhiteSpace(changeRequest.StudentMssv))
            {
                await _hubContext.Clients.Group(IncidentHub.GetStudentGroup(changeRequest.StudentMssv))
                    .SendAsync("VehicleChangeReviewed", changeRequest, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Vehicle change review {RequestId} was persisted but SignalR broadcast failed.", changeRequest.Id);
        }
    }

    public async Task DispatchOperationalNoticeChangedAsync(OperationalNoticeDto notice, string eventName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);

        try
        {
            await _hubContext.Clients.Group(IncidentHub.WardensGroup)
                .SendAsync(eventName, notice, cancellationToken);

            if (string.Equals(notice.TargetScope, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                await _hubContext.Clients.All.SendAsync(eventName, notice, cancellationToken);
                return;
            }

            if (string.Equals(notice.TargetScope, "BUILDINGS", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var code in notice.TargetBuildings.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    await _hubContext.Clients.Group(IncidentHub.GetBuildingGroup(code))
                        .SendAsync(eventName, notice, cancellationToken);
                }
                return;
            }

            if (string.Equals(notice.TargetScope, "ROOMS", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var room in notice.TargetRooms)
                {
                    if (!string.IsNullOrWhiteSpace(room.BuildingCode) && !string.IsNullOrWhiteSpace(room.RoomNumber))
                    {
                        await _hubContext.Clients.Group(IncidentHub.GetRoomGroup(room.BuildingCode, room.RoomNumber))
                            .SendAsync(eventName, notice, cancellationToken);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Operational notice {NoticeId} was persisted but SignalR broadcast failed.", notice.Id);
        }
    }

    public async Task DispatchToGroupAsync(string groupName, string eventName, object payload, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupName);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);

        try
        {
            await _hubContext.Clients.Group(groupName)
                .SendAsync(eventName, payload, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to dispatch {EventName} to group {GroupName}", eventName, groupName);
        }
    }
}
