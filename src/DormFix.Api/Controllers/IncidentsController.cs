using System.Security.Claims;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Incidents;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Application.Exceptions;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using DormFix.Domain.Interfaces;
using DormFix.Infrastructure.Data;
using DormFix.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Student,Warden,SuperAdmin")]
public class IncidentsController : ControllerBase
{
    private readonly DormFixDbContext _context;
    private readonly IncidentService _incidentService;
    private readonly StudentAccountSynchronizer _studentAccountSynchronizer;
    private readonly INotificationDispatcher _notificationDispatcher;
    private readonly IncidentAttachmentStorage _attachmentStorage;
    private readonly ILogger<IncidentsController> _logger;

    public IncidentsController(
        DormFixDbContext context,
        IncidentService incidentService,
        StudentAccountSynchronizer studentAccountSynchronizer,
        INotificationDispatcher notificationDispatcher,
        IncidentAttachmentStorage attachmentStorage,
        ILogger<IncidentsController> logger)
    {
        _context = context;
        _incidentService = incidentService;
        _studentAccountSynchronizer = studentAccountSynchronizer;
        _notificationDispatcher = notificationDispatcher;
        _attachmentStorage = attachmentStorage;
        _logger = logger;
    }

    private static readonly TimeSpan VietnamUtcOffset = TimeSpan.FromHours(7);

    /// <summary>
    /// Retrieves a list of incident reports matching query filters.
    /// Wardens have visibility across all dormitories; Students view tickets for their account or room.
    /// Supports optional scope=active|history, closedWithinDays, year/month (Vietnam UTC+7 close date),
    /// room search, and pagination while preserving backward compatibility.
    /// </summary>
    [HttpGet]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<List<IncidentDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetIncidents(
        [FromQuery] int? roomId,
        [FromQuery] int? reporterId,
        [FromQuery] IncidentStatus? status,
        [FromQuery] PriorityLevel? priority,
        [FromQuery] string? buildingCode,
        [FromQuery] bool? isEmergency,
        [FromQuery] string? search,
        [FromQuery] string? scope = null,
        [FromQuery] int? closedWithinDays = null,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        [FromQuery] string? room = null,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedScope = string.IsNullOrWhiteSpace(scope) ? null : scope.Trim().ToLowerInvariant();
        if (normalizedScope is not null and not "active" and not "history")
        {
            return BadRequest(ApiResponse.Fail("Tham số scope chỉ hỗ trợ 'active' hoặc 'history'."));
        }

        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return BadRequest(ApiResponse.Fail("Tham số month phải nằm trong khoảng từ 1 đến 12."));
        }

        if (year.HasValue && (year.Value < 2000 || year.Value > 2100))
        {
            return BadRequest(ApiResponse.Fail("Tham số year không hợp lệ."));
        }

        var isWarden = User.IsInRole(UserRole.Warden.ToString()) || User.IsInRole(UserRole.SuperAdmin.ToString());
        var currentStudentCode = User.FindFirst("student_code")?.Value;

        var query = _context.IncidentReports
            .Include(i => i.Room)
                .ThenInclude(r => r!.Building)
            .Include(i => i.Reporter)
            .Include(i => i.Category)
            .Include(i => i.Attachments)
            .Include(i => i.StatusLogs)
                .ThenInclude(l => l.Actor)
            .AsNoTracking()
            .AsQueryable();

        // Students only see their own tickets unless specifically querying their room
        if (!isWarden)
        {
            var assignment = await _context.RoomAssignments.AsNoTracking()
                .FirstOrDefaultAsync(item => item.StudentMssv == currentStudentCode && item.Status == RoomAssignmentStatus.Active, cancellationToken);
            query = assignment is null
                ? query.Where(i => i.Reporter != null && i.Reporter.StudentCode == currentStudentCode)
                : query.Where(i => (i.Reporter != null && i.Reporter.StudentCode == currentStudentCode) || i.RoomId == assignment.RoomId);
        }

        if (roomId.HasValue)
        {
            query = query.Where(i => i.RoomId == roomId.Value);
        }

        if (reporterId.HasValue)
        {
            query = query.Where(i => i.ReporterId == reporterId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(i => i.Status == status.Value);
        }

        if (priority.HasValue)
        {
            query = query.Where(i => i.FinalPriority == priority.Value);
        }

        if (isEmergency.HasValue)
        {
            query = query.Where(i => i.IsEmergency == isEmergency.Value);
        }

        if (!string.IsNullOrWhiteSpace(buildingCode))
        {
            var normalizedBuilding = buildingCode.Trim().ToLower();
            query = query.Where(i => i.Room != null && i.Room.Building != null && i.Room.Building.Code.ToLower() == normalizedBuilding);
        }

        if (!string.IsNullOrWhiteSpace(room))
        {
            query = ApplyRoomQueryFilter(query, room, !string.IsNullOrWhiteSpace(buildingCode));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.ToLower().Trim();
            query = query.Where(i =>
                i.TicketCode.ToLower().Contains(s) ||
                i.Description.ToLower().Contains(s) ||
                (i.Room != null && i.Room.RoomNumber.ToLower().Contains(s)) ||
                (i.Room != null && i.Room.Building != null && i.Room.Building.Code.ToLower().Contains(s)));
        }

        // Scope filtering applies only to Warden/SuperAdmin views; Students always retain full room history.
        if (isWarden && normalizedScope == "active")
        {
            var windowDays = closedWithinDays.HasValue && closedWithinDays.Value > 0 ? closedWithinDays.Value : 3;
            var cutoffUtc = DateTime.UtcNow.AddDays(-windowDays);
            query = query.Where(i =>
                (i.Status != IncidentStatus.Closed && i.Status != IncidentStatus.Rejected) ||
                ((i.ClosedAt ?? i.UpdatedAt ?? i.CreatedAt) >= cutoffUtc));
        }
        else if (isWarden && normalizedScope == "history")
        {
            query = query.Where(i => i.Status == IncidentStatus.Closed || i.Status == IncidentStatus.Rejected);
            if (year.HasValue || month.HasValue)
            {
                var targetYear = year ?? (DateTime.UtcNow + VietnamUtcOffset).Year;
                var (startUtc, endUtc) = GetVietnamMonthRangeUtc(targetYear, month);
                query = query.Where(i =>
                    (i.ClosedAt ?? i.UpdatedAt ?? i.CreatedAt) >= startUtc &&
                    (i.ClosedAt ?? i.UpdatedAt ?? i.CreatedAt) < endUtc);
            }
        }

        IOrderedQueryable<IncidentReport> orderedQuery = isWarden && normalizedScope == "history"
            ? query
                .OrderByDescending(i => i.ClosedAt ?? i.UpdatedAt ?? i.CreatedAt)
                .ThenByDescending(i => i.Id)
            : query
                .OrderByDescending(i => i.IsEmergency)
                .ThenBy(i => i.FinalPriority)
                .ThenByDescending(i => i.CreatedAt);

        IQueryable<IncidentReport> finalQuery = orderedQuery;
        if (page.HasValue || pageSize.HasValue)
        {
            var safePage = Math.Max(1, page ?? 1);
            var safePageSize = Math.Clamp(pageSize ?? 50, 1, 200);
            finalQuery = finalQuery.Skip((safePage - 1) * safePageSize).Take(safePageSize);
        }

        var incidents = await finalQuery.ToListAsync(cancellationToken);

        var dtos = incidents.Select(MapToDto).ToList();
        return Ok(ApiResponse<List<IncidentDto>>.Ok(dtos));
    }

    /// <summary>
    /// Returns current-month completion KPI metrics (Vietnam UTC+7) and count of archived tickets older than the active window.
    /// </summary>
    [HttpGet("summary")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IncidentSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetIncidentSummary(
        [FromQuery] int? closedWithinDays = null,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = DateTime.UtcNow;
        var nowVn = nowUtc + VietnamUtcOffset;
        var (monthStartUtc, monthEndUtc) = GetVietnamMonthRangeUtc(nowVn.Year, nowVn.Month);
        var windowDays = closedWithinDays.HasValue && closedWithinDays.Value > 0 ? closedWithinDays.Value : 3;
        var cutoffUtc = nowUtc.AddDays(-windowDays);

        var rows = await _context.IncidentReports
            .AsNoTracking()
            .Select(i => new
            {
                i.Status,
                i.CreatedAt,
                i.ClosedAt,
                i.UpdatedAt
            })
            .ToListAsync(cancellationToken);

        var totalThisMonth = 0;
        var resolvedThisMonth = 0;
        var archivedClosedCount = 0;

        foreach (var row in rows)
        {
            var effectiveClosedUtc = NormalizeUtc(row.ClosedAt ?? row.UpdatedAt ?? row.CreatedAt);
            var createdUtc = NormalizeUtc(row.CreatedAt);

            if (row.Status is IncidentStatus.Closed or IncidentStatus.Rejected)
            {
                if (effectiveClosedUtc < cutoffUtc)
                {
                    archivedClosedCount++;
                }
            }

            if (row.Status == IncidentStatus.Rejected)
            {
                continue;
            }

            var createdInMonth = createdUtc >= monthStartUtc && createdUtc < monthEndUtc;
            var isOpenCarryover = row.Status is IncidentStatus.Pending or IncidentStatus.InProgress or IncidentStatus.Fixed;
            var closedInMonth = row.Status == IncidentStatus.Closed && effectiveClosedUtc >= monthStartUtc && effectiveClosedUtc < monthEndUtc;

            if (createdInMonth || isOpenCarryover || closedInMonth)
            {
                totalThisMonth++;
                if (row.Status is IncidentStatus.Fixed or IncidentStatus.Closed)
                {
                    resolvedThisMonth++;
                }
            }
        }

        var rate = totalThisMonth > 0
            ? (int)Math.Round(resolvedThisMonth * 100.0 / totalThisMonth, MidpointRounding.AwayFromZero)
            : 0;

        var summary = new IncidentSummaryDto
        {
            Year = nowVn.Year,
            Month = nowVn.Month,
            TotalThisMonth = totalThisMonth,
            ResolvedThisMonth = resolvedThisMonth,
            ResolvedRatePercent = rate,
            ArchivedClosedCount = archivedClosedCount
        };

        return Ok(ApiResponse<IncidentSummaryDto>.Ok(summary));
    }

    /// <summary>
    /// Retrieves a single incident report by identifier.
    /// </summary>
    [HttpGet("{id:int}")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<IncidentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetIncidentById(int id)
    {
        var incident = await _context.IncidentReports
            .Include(i => i.Room)
                .ThenInclude(r => r!.Building)
            .Include(i => i.Reporter)
            .Include(i => i.Category)
            .Include(i => i.Attachments)
            .Include(i => i.StatusLogs)
                .ThenInclude(l => l.Actor)
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == id);

        if (incident == null)
        {
            return NotFound(ApiResponse.Fail($"Không tìm thấy phiếu sự cố #{id}."));
        }

        var isWarden = User.IsInRole(UserRole.Warden.ToString()) || User.IsInRole(UserRole.SuperAdmin.ToString());
        var currentStudentCode = User.FindFirst("student_code")?.Value;

        var isReporter = isWarden || string.Equals(incident.Reporter?.StudentCode, currentStudentCode, StringComparison.OrdinalIgnoreCase);
        if (!isReporter)
        {
            var activeRoomId = await _context.RoomAssignments.AsNoTracking()
                .Where(item => item.StudentMssv == currentStudentCode && item.Status == RoomAssignmentStatus.Active)
                .Select(item => (int?)item.RoomId)
                .FirstOrDefaultAsync();
            if (activeRoomId != incident.RoomId)
            {
                return Forbid();
            }
        }

        return Ok(ApiResponse<IncidentDto>.Ok(MapToDto(incident)));
    }

    /// <summary>Creates a repair request from the active resident's server-side room assignment.</summary>
    [HttpPost]
    [Authorize(Roles = "Student")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(28 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 28 * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<IncidentDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateIncident(
        [FromForm] CreateIncidentRequest request,
        [FromForm] List<IFormFile>? attachments,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu báo cáo không hợp lệ."));
        attachments ??= [];
        try
        {
            await IncidentAttachmentStorage.ValidateBatchAsync(attachments, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            return BadRequest(ApiResponse.Fail(exception.Message));
        }

        var studentCode = User.FindFirst("student_code")?.Value;
        if (string.IsNullOrWhiteSpace(studentCode))
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có mã sinh viên hợp lệ."));

        User reporter;
        try
        {
            reporter = await _studentAccountSynchronizer.SynchronizeAsync(studentCode, cancellationToken);
        }
        catch (KeyNotFoundException exception)
        {
            return Unauthorized(ApiResponse.Fail(exception.Message));
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(ApiResponse.Fail(exception.Message));
        }

        var storedFiles = new List<StoredIncidentAttachment>();
        try
        {
            foreach (var file in attachments)
                storedFiles.Add(await _attachmentStorage.SaveAsync(file, cancellationToken));
        }
        catch (InvalidDataException exception)
        {
            foreach (var stored in storedFiles) await _attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return BadRequest(ApiResponse.Fail(exception.Message));
        }
        catch (CloudinaryUploadException exception)
        {
            foreach (var stored in storedFiles) await _attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse.Fail(exception.Message));
        }

        var privateAttachments = storedFiles.Select(stored => new ReportAttachment
        {
            StorageKey = stored.StorageKey,
            MediaType = stored.MediaType,
            FileSize = stored.FileSize,
            FileUrl = string.Empty
        }).ToArray();
        IncidentReport incident;
        try
        {
            incident = await _incidentService.CreateRepairAsync(
                reporter.Id, request.CategoryId, request.Description, request.PreferredTimeSlot, privateAttachments, cancellationToken);
        }
        catch (DuplicateIncidentException exception)
        {
            foreach (var stored in storedFiles) await _attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return Conflict(ApiResponse.Fail(exception.Message));
        }
        catch (KeyNotFoundException exception)
        {
            foreach (var stored in storedFiles) await _attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return BadRequest(ApiResponse.Fail(exception.Message));
        }
        catch (InvalidOperationException exception)
        {
            foreach (var stored in storedFiles) await _attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return Conflict(ApiResponse.Fail(exception.Message));
        }
        catch
        {
            foreach (var stored in storedFiles) await _attachmentStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            throw;
        }

        var dto = MapToDto(incident);
        await _notificationDispatcher.DispatchIncidentCreatedAsync(dto, cancellationToken);
        _logger.LogInformation("Incident {TicketCode} persisted for assigned room {RoomId}.", incident.TicketCode, incident.RoomId);
        return CreatedAtAction(nameof(GetIncidentById), new { id = incident.Id }, ApiResponse<IncidentDto>.Ok(dto, "Gửi báo cáo sự cố thành công."));
    }

    /// <summary>Returns a private photo or short video only to the reporting student, their current roommates, or a Warden.</summary>
    [HttpGet("{id:int}/attachments/{attachmentId:int}")]
    [Authorize]
    public async Task<IActionResult> GetAttachment(int id, int attachmentId, CancellationToken cancellationToken)
    {
        var attachment = await _context.ReportAttachments
            .Include(item => item.IncidentReport)
                .ThenInclude(incident => incident!.Reporter)
            .FirstOrDefaultAsync(item => item.Id == attachmentId && item.ReportId == id, cancellationToken);
        if (attachment?.IncidentReport is null) return NotFound(ApiResponse.Fail("Không tìm thấy tệp đính kèm."));
        if (!await CanViewIncidentAsync(attachment.IncidentReport, cancellationToken)) return Forbid();
        Stream? stream;
        try
        {
            stream = await _attachmentStorage.OpenReadAsync(attachment.StorageKey, cancellationToken);
        }
        catch (InvalidDataException)
        {
            return NotFound(ApiResponse.Fail("Tệp đính kèm không hợp lệ hoặc không còn trên hệ thống."));
        }
        if (stream is null) return NotFound(ApiResponse.Fail("Tệp đính kèm không còn trên hệ thống."));
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        return File(stream, attachment.MediaType, enableRangeProcessing: stream.CanSeek);
    }

    /// <summary>Accepts or rejects a repair completion. Rejection requires student feedback.</summary>
    [HttpPost("{id:int}/feedback")]
    [Authorize(Roles = "Student")]
    [ProducesResponseType(typeof(ApiResponse<IncidentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SubmitRepairFeedback(int id, [FromBody] RepairFeedbackRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || (!request.Accepted && string.IsNullOrWhiteSpace(request.Feedback)))
            return BadRequest(ApiResponse.Fail("Phản hồi chưa đạt là bắt buộc và tối đa 500 ký tự."));
        var incident = await LoadIncidentAsync(id, cancellationToken);
        if (incident is null) return NotFound(ApiResponse.Fail("Không tìm thấy phiếu sự cố."));
        var studentCode = User.FindFirst("student_code")?.Value;
        if (!string.Equals(incident.Reporter?.StudentCode, studentCode, StringComparison.OrdinalIgnoreCase)) return Forbid();
        if (incident.Status != IncidentStatus.Fixed) return Conflict(ApiResponse.Fail("Chỉ có thể nghiệm thu phiếu đã sửa xong."));
        try
        {
            await _incidentService.SubmitRepairFeedbackAsync(incident, incident.ReporterId, request, cancellationToken);
        }
        catch (DormFixDomainException exception)
        {
            return Conflict(ApiResponse.Fail(exception.Message));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(ApiResponse.Fail("Phiếu vừa được cập nhật. Vui lòng tải lại trạng thái rồi thử lại."));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return BadRequest(ApiResponse.Fail(exception.Message));
        }
        var dto = MapToDto(incident);
        await _notificationDispatcher.DispatchIncidentStatusChangedAsync(dto, request.Feedback ?? "Sinh viên nghiệm thu đạt.", cancellationToken);
        return Ok(ApiResponse<IncidentDto>.Ok(dto, request.Accepted ? "Đã nghiệm thu và đóng phiếu." : "Đã chuyển phiếu về Đang sửa theo phản hồi của bạn."));
    }

    /// <summary>
    /// Updates an incident's lifecycle status with optimistic concurrency control (US-5.2).
    /// Prevents duplicate overwrites by competing wardens using RowVersion.
    /// </summary>
    [HttpPut("{id:int}/status")]
    [HttpPatch("{id:int}/status")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IncidentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateStatus(int id, [FromBody] UpdateIncidentStatusRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(request.NewStatus))
            return BadRequest(ApiResponse.Fail("Dữ liệu cập nhật không hợp lệ."));

        var incident = await LoadIncidentAsync(id, cancellationToken);
        if (incident is null) return NotFound(ApiResponse.Fail($"Không tìm thấy phiếu sự cố #{id}."));
        var wardenId = GetCurrentUserId();
        try
        {
            await _incidentService.UpdateRepairStatusAsync(incident, request, wardenId, cancellationToken);
        }
        catch (IncidentConcurrencyException exception)
        {
            return Conflict(ApiResponse.Fail(exception.Message));
        }
        catch (ArgumentException exception)
        {
            return BadRequest(ApiResponse.Fail(exception.Message));
        }
        catch (DormFixDomainException exception)
        {
            return Conflict(ApiResponse.Fail(exception.Message));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(ApiResponse.Fail("Phiếu vừa được cập nhật bởi quản sinh khác. Vui lòng tải lại dữ liệu."));
        }

        var dto = MapToDto(incident);
        await _notificationDispatcher.DispatchIncidentStatusChangedAsync(dto, request.Note ?? request.TechnicianNote, cancellationToken);
        _logger.LogInformation("Incident {TicketCode} changed to {Status} by warden #{WardenId}", incident.TicketCode, incident.Status, wardenId);
        return Ok(ApiResponse<IncidentDto>.Ok(dto, $"Đã cập nhật trạng thái phiếu thành '{dto.StatusLabel}'."));
    }

    /// <summary>
    /// Allows a warden to manually override the priority assigned by Auto-Triage (US-5.3).
    /// </summary>
    [HttpPut("{id:int}/priority")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IncidentDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> OverridePriority(int id, [FromBody] OverridePriorityRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest(ApiResponse.Fail("Dữ liệu không hợp lệ."));
        }

        var incident = await _context.IncidentReports
            .Include(i => i.Room)
                .ThenInclude(r => r!.Building)
            .Include(i => i.Reporter)
            .Include(i => i.Category)
            .Include(i => i.Attachments)
            .Include(i => i.StatusLogs)
            .FirstOrDefaultAsync(i => i.Id == id, cancellationToken);

        if (incident == null)
        {
            return NotFound(ApiResponse.Fail($"Không tìm thấy phiếu sự cố #{id}."));
        }

        var wardenId = GetCurrentUserId();
        try
        {
            incident.OverridePriority(request.NewPriority, wardenId, request.Reason);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(ApiResponse.Fail("Phiếu vừa được cập nhật bởi quản sinh khác. Vui lòng tải lại dữ liệu."));
        }
        catch (DormFixDomainException exception)
        {
            return Conflict(ApiResponse.Fail(exception.Message));
        }

        var dto = MapToDto(incident);
        await _notificationDispatcher.DispatchIncidentStatusChangedAsync(dto, $"Quản sinh đã điều chỉnh mức độ ưu tiên thành {dto.PriorityLabel}.", cancellationToken);
        await _notificationDispatcher.DispatchToGroupAsync("Group_Warden", "PriorityOverridden", dto, cancellationToken);

        return Ok(ApiResponse<IncidentDto>.Ok(dto, "Điều chỉnh mức ưu tiên thành công."));
    }

    // ==========================================
    // Private Helpers
    // ==========================================

    private static (DateTime StartUtc, DateTime EndUtc) GetVietnamMonthRangeUtc(int year, int? month)
    {
        var startLocal = month.HasValue
            ? new DateTime(year, month.Value, 1, 0, 0, 0, DateTimeKind.Unspecified)
            : new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var endLocal = month.HasValue ? startLocal.AddMonths(1) : startLocal.AddYears(1);

        var startUtc = DateTime.SpecifyKind(startLocal - VietnamUtcOffset, DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(endLocal - VietnamUtcOffset, DateTimeKind.Utc);
        return (startUtc, endUtc);
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }

    private static bool IsBuildingCodeToken(string token)
    {
        if (token.Length < 2 || token[0] != 'a')
        {
            return false;
        }

        for (var idx = 1; idx < token.Length; idx++)
        {
            if (!char.IsDigit(token[idx]))
            {
                return false;
            }
        }

        return true;
    }

    private static string StripRoomPrefix(string token)
    {
        if (token.StartsWith("p.", StringComparison.Ordinal) && token.Length > 2 && char.IsDigit(token[2]))
        {
            return token[2..];
        }

        if (token.StartsWith('p') && token.Length > 1 && char.IsDigit(token[1]))
        {
            return token[1..];
        }

        return token;
    }

    private static IQueryable<IncidentReport> ApplyRoomQueryFilter(
        IQueryable<IncidentReport> query,
        string roomInput,
        bool hasExplicitBuilding)
    {
        var tokens = roomInput
            .Trim()
            .ToLowerInvariant()
            .Split([' ', '-', '·', '/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var token in tokens)
        {
            if (token is "tòa" or "toa" or "phòng" or "phong")
            {
                continue;
            }

            if (IsBuildingCodeToken(token))
            {
                var buildingToken = token;
                query = query.Where(i => i.Room != null && i.Room.Building != null && i.Room.Building.Code.ToLower() == buildingToken);
                continue;
            }

            var rawToken = token;
            var strippedToken = StripRoomPrefix(rawToken);
            if (!string.Equals(strippedToken, rawToken, StringComparison.Ordinal))
            {
                query = query.Where(i =>
                    i.TicketCode.ToLower().Contains(rawToken) ||
                    (i.Room != null && (i.Room.RoomNumber.ToLower().Contains(rawToken) || i.Room.RoomNumber.ToLower().Contains(strippedToken))));
            }
            else
            {
                query = query.Where(i =>
                    i.TicketCode.ToLower().Contains(rawToken) ||
                    (i.Room != null && i.Room.RoomNumber.ToLower().Contains(rawToken)));
            }
        }

        _ = hasExplicitBuilding;
        return query;
    }

    private int GetCurrentUserId()
    {
        var idClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return int.TryParse(idClaim, out var id) ? id : 0;
    }

    private Task<IncidentReport?> LoadIncidentAsync(int id, CancellationToken cancellationToken) => _context.IncidentReports
        .Include(item => item.Room).ThenInclude(room => room!.Building)
        .Include(item => item.Reporter)
        .Include(item => item.Category)
        .Include(item => item.Attachments)
        .Include(item => item.StatusLogs).ThenInclude(log => log.Actor)
        .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

    private async Task<bool> CanViewIncidentAsync(IncidentReport incident, CancellationToken cancellationToken)
    {
        if (User.IsInRole(UserRole.Warden.ToString()) || User.IsInRole(UserRole.SuperAdmin.ToString())) return true;
        var studentCode = User.FindFirst("student_code")?.Value;
        if (string.Equals(incident.Reporter?.StudentCode, studentCode, StringComparison.OrdinalIgnoreCase)) return true;
        var activeRoomId = await _context.RoomAssignments.AsNoTracking()
            .Where(item => item.StudentMssv == studentCode && item.Status == RoomAssignmentStatus.Active)
            .Select(item => (int?)item.RoomId)
            .FirstOrDefaultAsync(cancellationToken);
        return activeRoomId == incident.RoomId;
    }

    private static IncidentDto MapToDto(IncidentReport i)
    {
        return new IncidentDto
        {
            Id = i.Id,
            TicketCode = i.TicketCode,
            RoomId = i.RoomId,
            RoomNumber = i.Room?.RoomNumber,
            Floor = i.Room?.Floor,
            BuildingCode = i.Room?.Building?.Code,
            BuildingName = i.Room?.Building?.Name,
            ReporterId = i.ReporterId,
            ReporterName = i.Reporter?.FullName,
            ReporterStudentCode = i.Reporter?.StudentCode,
            ReporterPhone = i.Reporter?.Phone,
            CategoryId = i.CategoryId,
            CategoryName = i.Category?.Name,
            Description = i.Description,
            PreferredTimeSlot = i.PreferredTimeSlot,
            ContractorName = i.ContractorName,
            TechnicianNote = i.TechnicianNote,
            ScheduledDate = i.ScheduledDate,
            StudentFeedback = i.StudentFeedback,
            FixedAt = i.FixedAt,
            ReviewDeadlineAt = i.ReviewDeadlineAt,
            AcceptedAt = i.AcceptedAt,
            ClosedAt = i.ClosedAt,
            AutoPriority = i.AutoPriority,
            FinalPriority = i.FinalPriority,
            Status = i.Status,
            IsEmergency = i.IsEmergency,
            RowVersion = i.RowVersion != null ? Convert.ToBase64String(i.RowVersion) : string.Empty,
            MergedIntoId = i.MergedIntoId,
            CreatedAt = i.CreatedAt,
            UpdatedAt = i.UpdatedAt,
            Attachments = i.Attachments.Select(a => new ReportAttachmentDto
            {
                Id = a.Id,
                FileUrl = $"/api/incidents/{i.Id}/attachments/{a.Id}",
                MediaType = a.MediaType,
                FileSize = a.FileSize
            }).ToList(),
            StatusLogs = i.StatusLogs.Select(l => new ReportStatusLogDto
            {
                Id = l.Id,
                ActorId = l.ActorId,
                ActorName = l.Actor?.FullName,
                FromStatus = l.FromStatus,
                ToStatus = l.ToStatus,
                FromPriority = l.FromPriority,
                ToPriority = l.ToPriority,
                Note = l.Note,
                CreatedAt = l.CreatedAt
            }).OrderBy(l => l.CreatedAt).ToList()
        };
    }
}
