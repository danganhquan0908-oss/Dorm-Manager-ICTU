using System.Security.Claims;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Incidents;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Controllers;

[ApiController]
[Route("api/sos")]
[Authorize(Roles = "Student,Warden,SuperAdmin")]
public sealed class SosController : ControllerBase
{
    private readonly DormFixDbContext _context;
    private readonly INotificationDispatcher _notifications;
    private readonly SosService _sos;
    private readonly ILogger<SosController> _logger;

    public SosController(DormFixDbContext context, INotificationDispatcher notifications, SosService sos, ILogger<SosController> logger)
    {
        _context = context;
        _notifications = notifications;
        _sos = sos;
        _logger = logger;
    }

    /// <summary>Persists and broadcasts an internal SOS alert. It never dials 114 or sends an SMS.</summary>
    [HttpPost("trigger")]
    [Authorize(Roles = "Student")]
    [ProducesResponseType(typeof(ApiResponse<SosAlertDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<SosAlertDto>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Trigger([FromBody] SosBeaconRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(request.SosType))
            return BadRequest(ApiResponse.Fail("Loại cảnh báo SOS không hợp lệ."));
        if (!string.IsNullOrWhiteSpace(request.RequestId)
            && !System.Text.RegularExpressions.Regex.IsMatch(request.RequestId, "^[A-Za-z0-9_-]{16,64}$"))
            return BadRequest(ApiResponse.Fail("RequestId của SOS không hợp lệ."));
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không hợp lệ."));

        try
        {
            var result = await _sos.TriggerAsync(userId, request, cancellationToken);
            _logger.LogWarning("Internal SOS {SosId} was persisted for account suffix {AccountSuffix}.",
                result.Alert.Id, Mask(result.Alert.StudentMssv));
            var message = result.Dispatched
                ? result.Created ? "Đã ghi nhận SOS và chuyển tín hiệu tới dashboard Quản sinh." : "Đã cập nhật cảnh báo SOS đang hoạt động."
                : "Đã lưu SOS; Quản sinh sẽ nhận cảnh báo khi kết nối được phục hồi.";
            var response = ApiResponse<SosAlertDto>.Ok(result.Alert, message);
            return result.Dispatched
                ? Ok(response)
                : StatusCode(StatusCodes.Status202Accepted, response);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (SosRequestConflictException exception)
        {
            return Conflict(ApiResponse.Fail(exception.Message));
        }
    }

    /// <summary>Lists active and unacknowledged SOS alerts for the Warden dashboard.</summary>
    [HttpGet("active")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SosAlertDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetActive(CancellationToken cancellationToken)
    {
        var alerts = await _context.SosAlerts
            .Where(alert => alert.Status != SosStatus.Resolved)
            .Include(alert => alert.Student)
            .Include(alert => alert.Room).ThenInclude(room => room!.Building)
            .OrderByDescending(alert => alert.TriggeredAt)
            .ToListAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<SosAlertDto>>.Ok(alerts.Select(Map).ToArray()));
    }

    /// <summary>Records that a Warden received an active SOS and stops its alarm.</summary>
    [HttpPost("{id:int}/acknowledge")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<SosAlertDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Acknowledge(int id, [FromBody] ResolveSosRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var actorId)) return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không hợp lệ."));
        var alert = await LoadAlertAsync(id, cancellationToken);
        if (alert is null) return NotFound(ApiResponse.Fail("Không tìm thấy cảnh báo SOS."));
        if (alert.Status == SosStatus.Resolved) return Conflict(ApiResponse.Fail("Cảnh báo SOS đã được xử lý."));

        var previousStatus = alert.Status;
        alert.Status = SosStatus.Acknowledged;
        alert.AcknowledgedAt ??= DateTime.UtcNow;
        alert.AcknowledgedBy = actorId;
        alert.HandledBy = request.HandledBy?.Trim();
        await _context.ReportStatusLogs.AddAsync(new ReportStatusLog
        {
            SosAlertId = alert.Id,
            ActorId = actorId,
            EventType = "SOS_ACKNOWLEDGED",
            FieldName = "Status",
            OldValue = previousStatus.ToString(),
            NewValue = alert.Status.ToString(),
            CreatedAt = DateTime.UtcNow
        }, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        var dto = Map(alert);
        await _notifications.DispatchSosAlertStatusChangedAsync(dto, cancellationToken);
        return Ok(ApiResponse<SosAlertDto>.Ok(dto, "Đã xác nhận cảnh báo SOS."));
    }

    /// <summary>Marks an SOS handled by the Warden's external response procedure.</summary>
    [HttpPost("{id:int}/resolve")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<SosAlertDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Resolve(int id, [FromBody] ResolveSosRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var actorId)) return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không hợp lệ."));
        var alert = await LoadAlertAsync(id, cancellationToken);
        if (alert is null) return NotFound(ApiResponse.Fail("Không tìm thấy cảnh báo SOS."));
        if (alert.Status == SosStatus.Resolved) return Conflict(ApiResponse.Fail("Cảnh báo SOS đã được xử lý."));

        var previousStatus = alert.Status;
        alert.Status = SosStatus.Resolved;
        alert.AcknowledgedAt ??= DateTime.UtcNow;
        alert.AcknowledgedBy ??= actorId;
        alert.HandledBy = request.HandledBy?.Trim() ?? alert.HandledBy;
        alert.ResolvedAt = DateTime.UtcNow;
        await _context.ReportStatusLogs.AddAsync(new ReportStatusLog
        {
            SosAlertId = alert.Id,
            ActorId = actorId,
            EventType = "SOS_RESOLVED",
            FieldName = "Status",
            OldValue = previousStatus.ToString(),
            NewValue = alert.Status.ToString(),
            Note = alert.HandledBy,
            CreatedAt = DateTime.UtcNow
        }, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        var dto = Map(alert);
        await _notifications.DispatchSosAlertStatusChangedAsync(dto, cancellationToken);
        return Ok(ApiResponse<SosAlertDto>.Ok(dto, "Đã đóng cảnh báo SOS."));
    }

    private Task<SosAlert?> LoadAlertAsync(int id, CancellationToken cancellationToken) => _context.SosAlerts
        .Include(alert => alert.Student)
        .Include(alert => alert.Room).ThenInclude(room => room!.Building)
        .FirstOrDefaultAsync(alert => alert.Id == id, cancellationToken);

    private bool TryGetCurrentUserId(out int userId) => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static SosAlertDto Map(SosAlert alert) => new()
    {
        Id = alert.Id,
        StudentMssv = alert.StudentMssv,
        StudentName = alert.Student?.FullName ?? "Không rõ",
        Phone = alert.Student?.Phone,
        RoomId = alert.RoomId,
        BuildingCode = alert.Room?.Building?.Code,
        RoomNumber = alert.Room?.RoomNumber,
        SosType = alert.SosType,
        Status = alert.Status,
        TriggeredAt = alert.TriggeredAt,
        DispatchedAt = alert.DispatchedAt,
        DeliveredAt = alert.DeliveredAt,
        DeliveryPending = !alert.DeliveredAt.HasValue,
        AcknowledgedAt = alert.AcknowledgedAt,
        ResolvedAt = alert.ResolvedAt,
        TriggerCount = alert.TriggerCount
    };

    private static string Mask(string code) => code.Length <= 3 ? "***" : $"***{code[^3..]}";
}
