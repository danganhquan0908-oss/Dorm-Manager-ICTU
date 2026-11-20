using DormFix.Application.DTOs.Incidents;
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
