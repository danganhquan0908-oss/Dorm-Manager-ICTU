using System.Security.Claims;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Notices;
using DormFix.Application.Services;
using DormFix.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DormFix.Api.Controllers;

/// <summary>
/// Manages plain-text operational notices across ALL / BUILDINGS / ROOMS mutually exclusive target scopes,
/// UTC+7 RoomAssignment residency-window history isolation, permanent ARCHIVED read-only lock,
/// water-outage restoration archival, and guarded private in-app translation (FR-022..FR-025).
/// Zero push notifications (FCM/APNs), zero read-tracking, zero lifestyle blog.
/// </summary>
[ApiController]
[Route("api/notices")]
[Authorize]
public sealed class NoticesController(
    NoticeService noticeService,
    NoticeTranslationService translationService) : ControllerBase
{
    private readonly NoticeService _noticeService = noticeService;
    private readonly NoticeTranslationService _translationService = translationService;

    /// <summary>Gets active or historical operational notices filtered by caller role and student UTC+7 RoomAssignment windows (FR-023).</summary>
    [HttpGet]
    [Authorize(Roles = "Student,Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<OperationalNoticeDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetNotices([FromQuery] string view = "active", CancellationToken cancellationToken = default)
    {
        try
        {
            var role = ResolveCallerRole();
            if (role is UserRole.Warden or UserRole.SuperAdmin)
            {
                var wardenNotices = await _noticeService.GetNoticesForWardenAsync(view, cancellationToken: cancellationToken);
                return Ok(ApiResponse<IReadOnlyList<OperationalNoticeDto>>.Ok(wardenNotices));
            }

            var studentCode = User.FindFirstValue("student_code");
            if (string.IsNullOrWhiteSpace(studentCode))
                return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có MSSV hợp lệ."));

            var studentNotices = await _noticeService.GetNoticesForStudentAsync(studentCode, view, cancellationToken: cancellationToken);
            return Ok(ApiResponse<IReadOnlyList<OperationalNoticeDto>>.Ok(studentNotices));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Publishes an operational notice immediately using one mutually exclusive scope: ALL, BUILDINGS, or ROOMS (FR-022).</summary>
    [HttpPost]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<OperationalNoticeDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> PublishNotice([FromBody] UpsertOperationalNoticeRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Dữ liệu thông báo vận hành không hợp lệ."));

        try
        {
            var published = await _noticeService.PublishAsync(request, GetCurrentUserId(), cancellationToken: cancellationToken);
            return StatusCode(StatusCodes.Status201Created,
                ApiResponse<OperationalNoticeDto>.Ok(published, "Đã phát hành thông báo vận hành thành công."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Edits an ACTIVE operational notice, bumping Version and atomically replacing NoticeTargets; rejects ARCHIVED notices with 409 (FR-022).</summary>
    [HttpPut("{noticeId:guid}")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<OperationalNoticeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateNotice(Guid noticeId, [FromBody] UpsertOperationalNoticeRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Dữ liệu cập nhật thông báo không hợp lệ."));

        try
        {
            var updated = await _noticeService.UpdateAsync(noticeId, request, GetCurrentUserId(), cancellationToken: cancellationToken);
            return Ok(ApiResponse<OperationalNoticeDto>.Ok(updated, "Đã cập nhật thông báo vận hành."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Marks a WATER_OUTAGE notice as water restored, archiving and permanently locking it read-only (FR-023).</summary>
    [HttpPost("{noticeId:guid}/water-restored")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<OperationalNoticeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> MarkWaterRestored(Guid noticeId, CancellationToken cancellationToken)
    {
        try
        {
            var archived = await _noticeService.MarkWaterRestoredAsync(noticeId, GetCurrentUserId(), cancellationToken: cancellationToken);
            return Ok(ApiResponse<OperationalNoticeDto>.Ok(archived, "Đã xác nhận có nước trở lại và lưu trữ khóa chỉ đọc thông báo."));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Manually archives an ACTIVE operational notice and locks it permanently read-only (FR-022).</summary>
    [HttpPost("{noticeId:guid}/archive")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<OperationalNoticeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ArchiveNotice(Guid noticeId, CancellationToken cancellationToken)
    {
        try
        {
            var archived = await _noticeService.ArchiveAsync(noticeId, GetCurrentUserId(), cancellationToken: cancellationToken);
            return Ok(ApiResponse<OperationalNoticeDto>.Ok(archived, "Đã lưu trữ và khóa chỉ đọc thông báo."));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Translates an operational notice on demand to Lao (lo), Khmer (km), or English (en) via the approved private provider (FR-025).</summary>
    [HttpPost("{noticeId:guid}/translate")]
    [Authorize(Roles = "Student,Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<TranslatedNoticeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<TranslatedNoticeDto>), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> TranslateNotice(Guid noticeId, [FromBody] TranslateNoticeRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Ngôn ngữ dịch không hợp lệ."));

        try
        {
            var result = await _translationService.TranslateNoticeAsync(
                noticeId,
                request.TargetLanguage,
                User.FindFirstValue("student_code"),
                ResolveCallerRole(),
                cancellationToken: cancellationToken);

            if (!result.TranslationAvailable)
            {
                return StatusCode(
                    StatusCodes.Status503ServiceUnavailable,
                    new ApiResponse<TranslatedNoticeDto>
                    {
                        Success = false,
                        Message = result.Message ?? "Dịch vụ dịch nội bộ chưa khả dụng; bản gốc tiếng Việt được giữ nguyên.",
                        Data = result
                    });
            }

            return Ok(ApiResponse<TranslatedNoticeDto>.Ok(result, "Đã dịch thông báo thành công."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
    }

    private int GetCurrentUserId()
    {
        var claim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(claim, out var id) ? id : 0;
    }

    private UserRole ResolveCallerRole()
    {
        if (User.IsInRole(UserRole.SuperAdmin.ToString())) return UserRole.SuperAdmin;
        if (User.IsInRole(UserRole.Warden.ToString())) return UserRole.Warden;
        if (User.IsInRole(UserRole.ParkingStaff.ToString())) return UserRole.ParkingStaff;
        return UserRole.Student;
    }
}
