using System.Security.Claims;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Common;
using DormFix.Application.Services;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using DormFix.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Controllers;

/// <summary>
/// Manages electricity and water tariffs, room meter readings, whole-room invoices, and SePay exception resolution.
/// </summary>
[ApiController]
[Route("api/utilities")]
[Authorize]
public sealed class UtilitiesController(
    BillingService billingService,
    UtilityImportService utilityImportService,
    SePayWebhookService webhookService,
    DormFixDbContext dbContext) : ControllerBase
{
    private const long MaximumUtilityImportBytes = 10 * 1024 * 1024;
    private static readonly string[] AllowedImportExtensions = [".xlsx", ".csv", ".pdf"];

    private readonly BillingService _billingService = billingService;
    private readonly UtilityImportService _utilityImportService = utilityImportService;
    private readonly SePayWebhookService _webhookService = webhookService;
    private readonly DormFixDbContext _dbContext = dbContext;

    /// <summary>Downloads a pre-formatted 14-column KTX utility Excel template populated with all dormitory rooms.</summary>
    [HttpGet("import-template")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    public async Task<IActionResult> DownloadImportTemplate(
        [FromQuery] int? periodMonth,
        [FromQuery] int? periodYear,
        CancellationToken cancellationToken)
    {
        var (bytes, fileName) = await _utilityImportService.GenerateTemplateAsync(periodMonth, periodYear, cancellationToken);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    /// <summary>Parses and previews an uploaded KTX utility workbook (.xlsx, .csv, or Excel-exported .pdf) without persisting changes.</summary>
    [HttpPost("import/preview")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [RequestSizeLimit(MaximumUtilityImportBytes)]
    [ProducesResponseType(typeof(ApiResponse<UtilityImportPreviewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PreviewUtilityImport(
        [FromForm] IFormFile file,
        [FromForm] int? periodMonth,
        [FromForm] int? periodYear,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateUtilityImportFile(file);
        if (validationError is not null)
            return BadRequest(ApiResponse.Fail(validationError));

        try
        {
            await using var stream = file.OpenReadStream();
            var preview = await _utilityImportService.PreviewAsync(stream, file.FileName, periodMonth, periodYear, cancellationToken: cancellationToken);
            return Ok(ApiResponse<UtilityImportPreviewDto>.Ok(preview, "Đã phân tích và tiền kiểm tra bảng điện nước thành công."));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Atomically records meter readings, auto-approves the extracted sheet rates, and issues whole-room SePay bills.</summary>
    [HttpPost("import/commit")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [RequestSizeLimit(MaximumUtilityImportBytes)]
    [ProducesResponseType(typeof(ApiResponse<UtilityImportCommitResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CommitUtilityImport(
        [FromForm] IFormFile file,
        [FromForm] int? periodMonth,
        [FromForm] int? periodYear,
        [FromForm] DateOnly? dueDate,
        [FromForm] string? approvalReference,
        [FromForm] bool skipErrorRows = false,
        CancellationToken cancellationToken = default)
    {
        var validationError = ValidateUtilityImportFile(file);
        if (validationError is not null)
            return BadRequest(ApiResponse.Fail(validationError));

        try
        {
            var actorId = GetCurrentUserId();
            var actorName = User.Identity?.Name ?? User.FindFirstValue("student_code") ?? $"Warden#{actorId}";
            await using var stream = file.OpenReadStream();
            var result = await _utilityImportService.CommitAsync(
                stream,
                file.FileName,
                actorId,
                actorName,
                periodMonth,
                periodYear,
                dueDate,
                approvalReference,
                skipErrorRows,
                cancellationToken: cancellationToken);

            return Ok(ApiResponse<UtilityImportCommitResultDto>.Ok(
                result,
                $"Đã phát hành thành công {result.IssuedBillsCount} hóa đơn điện nước cấp phòng (kỳ {result.PeriodMonth:D2}/{result.PeriodYear})."));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    private static string? ValidateUtilityImportFile(IFormFile? file)
    {
        if (file is null || file.Length == 0)
            return "Vui lòng chọn hoặc kéo thả tệp bảng tổng hợp điện nước (.xlsx, .csv hoặc .pdf).";
        if (file.Length > MaximumUtilityImportBytes)
            return "Dung lượng tệp vượt quá giới hạn 10 MB.";
        var ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
        if (!AllowedImportExtensions.Contains(ext))
            return "Định dạng không hỗ trợ. Chỉ chấp nhận tệp Excel (.xlsx), CSV (.csv) hoặc PDF xuất từ Excel (.pdf).";
        return null;
    }

    [HttpGet("tariffs")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<UtilityTariffDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTariffs(CancellationToken cancellationToken)
    {
        var tariffs = await _billingService.GetTariffsAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<UtilityTariffDto>>.Ok(tariffs));
    }

    [HttpPost("tariffs")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<UtilityTariffDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateTariff([FromBody] UpsertUtilityTariffRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu biểu giá không hợp lệ."));
        try
        {
            var actorId = GetCurrentUserId();
            var actorName = User.Identity?.Name ?? User.FindFirstValue("student_code") ?? $"Warden#{actorId}";
            var tariff = await _billingService.CreateTariffAsync(request, actorId, actorName, cancellationToken);
            return StatusCode(StatusCodes.Status201Created, ApiResponse<UtilityTariffDto>.Ok(tariff, "Đã lưu cấu hình biểu giá điện nước."));
        }
        catch (Exception ex) when (ex is ArgumentException or DormFixDomainException or InvalidOperationException)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
    }

    [HttpPost("meter-readings")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<MeterRecordingOutcomeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordMeterReading([FromBody] RecordMeterReadingRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu chốt chỉ số không hợp lệ."));
        try
        {
            var outcome = await _billingService.RecordMeterReadingAsync(request, GetCurrentUserId(), cancellationToken: cancellationToken);
            return Ok(ApiResponse<MeterRecordingOutcomeDto>.Ok(outcome, outcome.Bill is null
                ? "Đã ghi nhận chỉ số điện nước."
                : "Đã ghi nhận chỉ số và phát hành hóa đơn phòng."));
        }
        catch (InvalidMeterReadingException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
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

    [HttpPost("meter-readings/{recordId:guid}/adjust")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<MeterRecordingOutcomeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AdjustMeterReading(Guid recordId, [FromBody] AdjustMeterReadingRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu điều chỉnh chỉ số không hợp lệ."));
        try
        {
            var outcome = await _billingService.AdjustMeterReadingAsync(recordId, request, GetCurrentUserId(), cancellationToken: cancellationToken);
            return Ok(ApiResponse<MeterRecordingOutcomeDto>.Ok(outcome, "Đã điều chỉnh chỉ số điện nước và lưu nhật ký kiểm toán."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (Exception ex) when (ex is InvalidOperationException or DormFixDomainException)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    [HttpPost("bills/issue")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<RoomUtilityBillDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> IssueRoomBill([FromBody] IssueRoomBillRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu phát hành hóa đơn không hợp lệ."));
        try
        {
            var bill = await _billingService.IssueRoomBillAsync(request, GetCurrentUserId(), cancellationToken: cancellationToken);
            return StatusCode(StatusCodes.Status201Created, ApiResponse<RoomUtilityBillDto>.Ok(bill, "Đã phát hành hóa đơn điện nước cấp phòng."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (Exception ex) when (ex is InvalidOperationException or DormFixDomainException)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    [HttpGet("bills")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RoomUtilityBillDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWardenBills(
        [FromQuery] string? buildingCode,
        [FromQuery] int? periodYear,
        [FromQuery] int? periodMonth,
        [FromQuery] UtilityBillStatus? status,
        CancellationToken cancellationToken)
    {
        var bills = await _billingService.GetWardenBillsAsync(buildingCode, periodYear, periodMonth, status, cancellationToken: cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<RoomUtilityBillDto>>.Ok(bills));
    }

    [HttpPut("bills/{billId:guid}/due-date")]
    [Authorize(Policy = "WardenOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<RoomUtilityBillDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateBillDueDate(Guid billId, [FromBody] UpdateBillDueDateRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Hạn thanh toán không hợp lệ."));
        try
        {
            var updated = await _billingService.UpdateDueDateAsync(billId, request.DueDate, cancellationToken: cancellationToken);
            return Ok(ApiResponse<RoomUtilityBillDto>.Ok(updated, "Đã cập nhật hạn thanh toán hóa đơn."));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (Exception ex) when (ex is DormFixDomainException or InvalidOperationException)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    [HttpGet("my-room/bills")]
    [Authorize(Policy = "StudentOnly")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RoomUtilityBillDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyRoomBills(CancellationToken cancellationToken)
    {
        var studentCode = User.FindFirstValue("student_code");
        if (string.IsNullOrWhiteSpace(studentCode))
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có MSSV hợp lệ."));
        try
        {
            var bills = await _billingService.GetStudentRoomBillsAsync(studentCode, cancellationToken: cancellationToken);
            return Ok(ApiResponse<IReadOnlyList<RoomUtilityBillDto>>.Ok(bills));
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, ApiResponse.Fail(ex.Message));
        }
    }

    [HttpGet("rooms/{roomId:int}/bill")]
    [Authorize(Roles = "Student,Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<RoomUtilityBillDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRoomBill(
        int roomId,
        [FromQuery] int? periodYear,
        [FromQuery] int? periodMonth,
        CancellationToken cancellationToken)
    {
        var isWardenOrAdmin = User.IsInRole(UserRole.Warden.ToString()) || User.IsInRole(UserRole.SuperAdmin.ToString());
        if (!isWardenOrAdmin)
        {
            var studentCode = User.FindFirstValue("student_code");
            var activeRoomId = await _dbContext.RoomAssignments.AsNoTracking()
                .Where(item => item.StudentMssv == studentCode && item.Status == RoomAssignmentStatus.Active)
                .Select(item => (int?)item.RoomId)
                .FirstOrDefaultAsync(cancellationToken);
            if (activeRoomId != roomId)
                return Forbid();
        }

        var bill = await _billingService.GetRoomBillAsync(roomId, periodYear, periodMonth, cancellationToken: cancellationToken);
        if (bill is null)
            return NotFound(ApiResponse.Fail("Phòng này chưa có hóa đơn điện nước phù hợp."));
        return Ok(ApiResponse<RoomUtilityBillDto>.Ok(bill));
    }

    [HttpGet("exceptions")]
    [Authorize(Roles = "Warden,ParkingStaff,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PaymentExceptionDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetExceptions([FromQuery] PaymentExceptionStatus? status, CancellationToken cancellationToken)
    {
        var role = ResolveCallerRole();
        var exceptions = await _webhookService.GetExceptionsForRoleAsync(role, status, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<PaymentExceptionDto>>.Ok(exceptions));
    }

    [HttpPost("exceptions/{exceptionId:guid}/resolve")]
    [Authorize(Roles = "Warden,ParkingStaff,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<PaymentExceptionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveException(Guid exceptionId, [FromBody] ResolvePaymentExceptionRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu xử lý ngoại lệ không hợp lệ."));
        try
        {
            var resolved = await _webhookService.ResolveExceptionAsync(exceptionId, request, GetCurrentUserId(), ResolveCallerRole(), cancellationToken);
            return Ok(ApiResponse<PaymentExceptionDto>.Ok(resolved, "Đã cập nhật kết quả đối soát ngoại lệ."));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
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
