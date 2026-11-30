using System.Security.Claims;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace DormFix.Infrastructure.Hubs;

/// <summary>
/// Real-time SignalR hub managing communication channels for Wardens and Students.
/// Supports groups "wardens" and individual "user_{userId}" channels.
/// </summary>
public class IncidentHub : Hub
{
    public const string WardensGroup = "Group_Warden";
    public const string ParkingStaffGroup = "Group_Parking";
    public static string GetUserGroup(int userId) => $"user_{userId}";
    public static string GetUserGroup(string userId) => $"user_{userId}";
    public static string GetStudentGroup(string studentCode) => $"student_{studentCode.Trim().ToUpperInvariant()}";
    public static string GetBuildingGroup(string buildingCode) => $"Group_Building_{buildingCode.Trim().ToUpperInvariant()}";
    public static string GetRoomGroup(string buildingCode, string roomNumber) => $"Group_Room_{buildingCode.Trim().ToUpperInvariant()}_{roomNumber.Trim().ToUpperInvariant()}";

    private readonly DormFixDbContext _context;
    private readonly ILogger<IncidentHub> _logger;
    private readonly WardenConnectionRegistry _wardenConnections;

    public IncidentHub(DormFixDbContext context, ILogger<IncidentHub> logger, WardenConnectionRegistry wardenConnections)
    {
        _context = context;
        _logger = logger;
        _wardenConnections = wardenConnections;
    }

    public override async Task OnConnectedAsync()
    {
        var user = Context.User;
        if (user?.Identity?.IsAuthenticated == true)
        {
            var userId = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var role = user.FindFirst(ClaimTypes.Role)?.Value;
            var studentCode = user.FindFirst("student_code")?.Value;

            if (!string.IsNullOrEmpty(userId))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, GetUserGroup(userId));
            }

            if (string.Equals(role, UserRole.Student.ToString(), StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(studentCode))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, GetStudentGroup(studentCode));
                var activeRoom = await _context.RoomAssignments.AsNoTracking()
                    .Where(assignment => assignment.StudentMssv == studentCode && assignment.Status == RoomAssignmentStatus.Active)
                    .Select(assignment => new { BuildingCode = assignment.Room!.Building!.Code, RoomNumber = assignment.Room.RoomNumber })
                    .FirstOrDefaultAsync(Context.ConnectionAborted);
                if (activeRoom is not null && !string.IsNullOrWhiteSpace(activeRoom.BuildingCode) && !string.IsNullOrWhiteSpace(activeRoom.RoomNumber))
                {
                    await Groups.AddToGroupAsync(Context.ConnectionId, GetBuildingGroup(activeRoom.BuildingCode));
                    await Groups.AddToGroupAsync(Context.ConnectionId, GetRoomGroup(activeRoom.BuildingCode, activeRoom.RoomNumber));
                }
            }

            if (string.Equals(role, "ParkingStaff", StringComparison.OrdinalIgnoreCase)
                || string.Equals(role, "SuperAdmin", StringComparison.OrdinalIgnoreCase))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, ParkingStaffGroup);
            }

            if (string.Equals(role, "Warden", StringComparison.OrdinalIgnoreCase)
                || string.Equals(role, "SuperAdmin", StringComparison.OrdinalIgnoreCase))
            {
                _wardenConnections.Add(Context.ConnectionId);
                await Groups.AddToGroupAsync(Context.ConnectionId, WardensGroup);
                var activeAlerts = await _context.SosAlerts
                    .Where(alert => alert.Status != SosStatus.Resolved)
                    .Include(alert => alert.Student)
                    .Include(alert => alert.Room)
                        .ThenInclude(room => room!.Building)
                    .OrderByDescending(alert => alert.TriggeredAt)
                    .ToListAsync(Context.ConnectionAborted);
                foreach (var alert in activeAlerts) alert.DispatchedAt = DateTime.UtcNow;
                if (activeAlerts.Count > 0)
                    await _context.SaveChangesAsync(Context.ConnectionAborted);

                foreach (var alert in activeAlerts)
                {
                    await Clients.Caller.SendAsync("ActiveSosReplayed", new
                    {
                        alert.Id,
                        StudentMssv = alert.StudentMssv,
                        StudentName = alert.Student?.FullName ?? "Không rõ",
                        Phone = alert.Student?.Phone,
                        RoomId = alert.RoomId,
                        BuildingCode = alert.Room?.Building?.Code,
                        RoomNumber = alert.Room?.RoomNumber,
                        SosType = alert.SosType,
                        Status = alert.Status,
                        alert.TriggeredAt,
                        alert.DispatchedAt,
                        alert.DeliveredAt,
                        DeliveryPending = !alert.DeliveredAt.HasValue,
                        alert.AcknowledgedAt,
                        alert.ResolvedAt,
                        alert.TriggerCount
                    }, Context.ConnectionAborted);
                }
            }
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _wardenConnections.Remove(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Explicitly joins the wardens broadcast channel.
    /// </summary>
    public async Task JoinWardensGroup()
    {
        EnsureWarden();
        _wardenConnections.Add(Context.ConnectionId);
        await Groups.AddToGroupAsync(Context.ConnectionId, WardensGroup);
    }

    /// <summary>
    /// Explicitly leaves the wardens broadcast channel.
    /// </summary>
    public async Task LeaveWardensGroup()
    {
        EnsureWarden();
        _wardenConnections.Remove(Context.ConnectionId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, WardensGroup);
    }

    /// <summary>Records that a connected Warden dashboard received a persisted SOS event.</summary>
    public async Task ConfirmSosAlertDelivered(int alertId)
    {
        EnsureWarden();
        var alert = await _context.SosAlerts.FirstOrDefaultAsync(item => item.Id == alertId, Context.ConnectionAborted);
        if (alert is null) return;

        if (alert.DeliveredAt.HasValue) return;
        alert.DeliveredAt = DateTime.UtcNow;
        await _context.SaveChangesAsync(Context.ConnectionAborted);
        if (alert.DispatchedAt.HasValue)
        {
            var elapsed = (alert.DeliveredAt.Value - alert.DispatchedAt.Value).TotalMilliseconds;
            if (elapsed > 1000)
                _logger.LogWarning("SOS {SosId} reached a Warden dashboard after the 1-second target: {ElapsedMilliseconds} ms.", alert.Id, elapsed);
            else
                _logger.LogInformation("SOS {SosId} was received by a Warden dashboard in {ElapsedMilliseconds} ms.", alert.Id, elapsed);
        }
    }

    /// <summary>
    /// Explicitly registers a connection for student-specific updates.
    /// </summary>
    public async Task JoinUserGroup(string userId)
    {
        var authenticatedId = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(authenticatedId) || !string.Equals(authenticatedId, userId, StringComparison.Ordinal))
            throw new HubException("Không thể tham gia kênh người dùng khác.");
        await Groups.AddToGroupAsync(Context.ConnectionId, GetUserGroup(authenticatedId));
    }

    /// <summary>
    /// Leaves student-specific updates group.
    /// </summary>
    public async Task LeaveUserGroup(string userId)
    {
        var authenticatedId = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(authenticatedId) || !string.Equals(authenticatedId, userId, StringComparison.Ordinal))
            throw new HubException("Không thể rời kênh người dùng khác.");
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GetUserGroup(authenticatedId));
    }

    private void EnsureWarden()
    {
        if (Context.User?.IsInRole(UserRole.Warden.ToString()) != true
            && Context.User?.IsInRole(UserRole.SuperAdmin.ToString()) != true)
            throw new HubException("Chỉ Quản sinh mới được truy cập kênh điều phối.");
    }
}
