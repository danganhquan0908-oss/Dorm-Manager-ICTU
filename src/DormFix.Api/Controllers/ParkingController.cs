using System.Security.Claims;
using DormFix.Api.Services;
using DormFix.Application.DTOs.Billing;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Parking;
using DormFix.Application.DTOs.Residents;
using DormFix.Application.Services;
using DormFix.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DormFix.Api.Controllers;

/// <summary>
/// Manages Monthly Parking System (MPS) electronic QR passes, vehicle registration &amp; plate-change approvals,
/// normalized license-plate lookup, month-count SePay renewals, checkout cash refunds, and MPS payment exceptions.
/// </summary>
[ApiController]
[Route("api/parking")]
[Authorize]
public sealed class ParkingController(
    ParkingService parkingService,
    SePayWebhookService webhookService,
    ParkingEvidenceStorage evidenceStorage) : ControllerBase
{
    private const long MaximumEvidenceBytes = 10 * 1024 * 1024;

    private readonly ParkingService _parkingService = parkingService;
    private readonly SePayWebhookService _webhookService = webhookService;
    private readonly ParkingEvidenceStorage _evidenceStorage = evidenceStorage;

    /// <summary>Gets the active student's QR pass, registered vehicles, contracts, change requests, and pending SePay renewals.</summary>
    [HttpGet("my-pass")]
    [Authorize(Policy = "StudentOnly")]
    [ProducesResponseType(typeof(ApiResponse<StudentParkingOverviewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMyPass(CancellationToken cancellationToken)
    {
        var studentCode = User.FindFirstValue("student_code");
        if (string.IsNullOrWhiteSpace(studentCode))
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có MSSV hợp lệ."));

        try
        {
            var overview = await _parkingService.GetStudentOverviewAsync(studentCode, cancellationToken: cancellationToken);
            return Ok(ApiResponse<StudentParkingOverviewDto>.Ok(overview));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Submits a new student vehicle registration with vehicle registration certificate (cà-vẹt) photo for ParkingStaff approval.</summary>
    [HttpPost("vehicles/register")]
    [Authorize(Policy = "StudentOnly")]
    [RequestSizeLimit(MaximumEvidenceBytes)]
    [ProducesResponseType(typeof(ApiResponse<VehicleChangeRequestDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegisterVehicle(
        [FromForm] string licensePlate,
        [FromForm] string vehicleType,
        [FromForm] IFormFile? registrationPhoto,
        [FromForm] string? registrationImageUrl,
        CancellationToken cancellationToken)
    {
        var studentCode = User.FindFirstValue("student_code");
        if (string.IsNullOrWhiteSpace(studentCode))
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có MSSV hợp lệ."));

        StoredParkingEvidence? stored = null;
        try
        {
            var imageUrl = registrationImageUrl?.Trim();
            if (registrationPhoto is not null && registrationPhoto.Length > 0)
            {
                stored = await _evidenceStorage.SaveAsync(registrationPhoto, cancellationToken);
                imageUrl = stored.StorageKey;
            }

            if (string.IsNullOrWhiteSpace(imageUrl))
                return BadRequest(ApiResponse.Fail("Vui lòng đính kèm ảnh giấy tờ đăng ký xe (cà-vẹt)."));

            var created = await _parkingService.SubmitVehicleRegistrationAsync(
                studentCode,
                licensePlate,
                vehicleType,
                imageUrl,
                stored?.StorageKey,
                stored?.MediaType,
                cancellationToken);

            return StatusCode(StatusCodes.Status201Created,
                ApiResponse<VehicleChangeRequestDto>.Ok(created, "Đã gửi yêu cầu đăng ký xe chờ Nhân viên Nhà xe phê duyệt."));
        }
        catch (CloudinaryUploadException ex)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse.Fail(ex.Message));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Submits a student plate-change or vehicle-change request with cà-vẹt photo for ParkingStaff approval (FR-014).</summary>
    [HttpPost("vehicles/{vehicleId:int}/change-requests")]
    [Authorize(Policy = "StudentOnly")]
    [RequestSizeLimit(MaximumEvidenceBytes)]
    [ProducesResponseType(typeof(ApiResponse<VehicleChangeRequestDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SubmitPlateChange(
        int vehicleId,
        [FromForm] string proposedLicensePlate,
        [FromForm] string? proposedVehicleType,
        [FromForm] IFormFile? registrationPhoto,
        [FromForm] string? registrationImageUrl,
        CancellationToken cancellationToken)
    {
        var studentCode = User.FindFirstValue("student_code");
        if (string.IsNullOrWhiteSpace(studentCode))
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có MSSV hợp lệ."));

        StoredParkingEvidence? stored = null;
        try
        {
            var imageUrl = registrationImageUrl?.Trim();
            if (registrationPhoto is not null && registrationPhoto.Length > 0)
            {
                stored = await _evidenceStorage.SaveAsync(registrationPhoto, cancellationToken);
                imageUrl = stored.StorageKey;
            }

            if (string.IsNullOrWhiteSpace(imageUrl))
                return BadRequest(ApiResponse.Fail("Vui lòng đính kèm ảnh giấy tờ đăng ký xe (cà-vẹt) khi đổi biển số."));

            var created = await _parkingService.SubmitPlateChangeAsync(
                studentCode,
                vehicleId,
                proposedLicensePlate,
                proposedVehicleType,
                imageUrl,
                stored?.StorageKey,
                stored?.MediaType,
                cancellationToken);

            return StatusCode(StatusCodes.Status201Created,
                ApiResponse<VehicleChangeRequestDto>.Ok(created, "Đã gửi yêu cầu đổi biển số xe chờ Nhà xe phê duyệt."));
        }
        catch (CloudinaryUploadException ex)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiResponse.Fail(ex.Message));
        }
        catch (UnauthorizedAccessException)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return Forbid();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return NotFound(ApiResponse.Fail(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            if (stored is not null) await _evidenceStorage.DeleteAsync(stored.StorageKey, CancellationToken.None);
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Streams a private vehicle registration certificate (cà-vẹt) image to the owning Student or ParkingStaff/SuperAdmin.</summary>
    [HttpGet("evidence/{requestId:guid}")]
    [Authorize(Roles = "Student,ParkingStaff,SuperAdmin")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEvidenceImage(Guid requestId, CancellationToken cancellationToken)
    {
        try
        {
            var meta = await _parkingService.GetEvidenceForDownloadAsync(
                requestId,
                User.FindFirstValue("student_code"),
                ResolveCallerRole(),
                cancellationToken);
            if (meta is null)
                return NotFound(ApiResponse.Fail("Không tìm thấy ảnh giấy tờ xe."));

            var stream = await _evidenceStorage.OpenReadAsync(meta.Value.StorageKey, cancellationToken);
            if (stream is null)
                return NotFound(ApiResponse.Fail("Tệp ảnh giấy tờ xe không còn trên hệ thống lưu trữ."));

            return File(stream, meta.Value.MediaType);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidDataException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Persists a positive month-count renewal request and returns a dynamic SePay VietQR for the MPS-only account (FR-015, T058).</summary>
    [HttpPost("contracts/{contractId:int}/renewals")]
    [Authorize(Policy = "StudentOnly")]
    [ProducesResponseType(typeof(ApiResponse<ParkingRenewalRequestDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateRenewal(
        int contractId,
        [FromBody] CreateParkingRenewalRequest request,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Số tháng gia hạn không hợp lệ."));

        var studentCode = User.FindFirstValue("student_code");
        if (string.IsNullOrWhiteSpace(studentCode))
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có MSSV hợp lệ."));

        try
        {
            var created = await _parkingService.CreateRenewalRequestAsync(studentCode, contractId, request, cancellationToken: cancellationToken);
            return StatusCode(StatusCodes.Status201Created,
                ApiResponse<ParkingRenewalRequestDto>.Ok(created, $"Đã tạo yêu cầu gia hạn {created.Months} tháng và mã VietQR Nhà xe MPS."));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or ArgumentException or OverflowException)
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

    /// <summary>Cancels a student's own unpaid pending renewal request.</summary>
    [HttpPost("renewals/{renewalId:guid}/cancel")]
    [Authorize(Policy = "StudentOnly")]
    [ProducesResponseType(typeof(ApiResponse<ParkingRenewalRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelRenewal(Guid renewalId, CancellationToken cancellationToken)
    {
        var studentCode = User.FindFirstValue("student_code");
        if (string.IsNullOrWhiteSpace(studentCode))
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không có MSSV hợp lệ."));

        try
        {
            var cancelled = await _parkingService.CancelRenewalRequestAsync(studentCode, renewalId, cancellationToken);
            return Ok(ApiResponse<ParkingRenewalRequestDto>.Ok(cancelled, "Đã hủy yêu cầu gia hạn đang chờ thanh toán."));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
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

    /// <summary>Gets the latest MPS renewal policy configuration (max months &amp; month-end arithmetic rule).</summary>
    [HttpGet("policy")]
    [Authorize(Roles = "Student,Warden,ParkingStaff,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<ParkingRenewalPolicyDto?>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRenewalPolicy(CancellationToken cancellationToken)
    {
        var policy = await _parkingService.GetLatestPolicyAsync(cancellationToken);
        return Ok(ApiResponse<ParkingRenewalPolicyDto?>.Ok(policy));
    }

    /// <summary>Configures and approves the MPS renewal policy (Warden, ParkingStaff, or SuperAdmin — T058 gate).</summary>
    [HttpPost("policy")]
    [Authorize(Roles = "Warden,ParkingStaff,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<ParkingRenewalPolicyDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpsertRenewalPolicy(
        [FromBody] UpsertParkingRenewalPolicyRequest request,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Thông tin chính sách gia hạn MPS không hợp lệ."));

        try
        {
            var actorId = GetCurrentUserId();
            var actorName = User.Identity?.Name ?? User.FindFirstValue("student_code") ?? $"Staff#{actorId}";
            var policy = await _parkingService.UpsertRenewalPolicyAsync(request, actorId, actorName, cancellationToken);
            return StatusCode(StatusCodes.Status201Created,
                ApiResponse<ParkingRenewalPolicyDto>.Ok(policy, "Đã lưu cấu hình chính sách gia hạn gửi xe MPS."));
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Looks up vehicles by normalized license plate or MSSV and returns only role-safe ParkingStaff fields (FR-013, T057).</summary>
    [HttpGet("lookup")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<VehicleLookupDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> LookupByPlate([FromQuery] string? plate, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plate))
            return BadRequest(ApiResponse.Fail("Vui lòng nhập biển số xe hoặc MSSV cần tra cứu."));

        var results = await _parkingService.LookupByPlateAsync(plate, cancellationToken: cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<VehicleLookupDto>>.Ok(results));
    }

    /// <summary>Lists vehicle registration and plate-change requests for ParkingStaff review (FR-014).</summary>
    [HttpGet("change-requests")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<VehicleChangeRequestDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetChangeRequests(
        [FromQuery] VehicleChangeRequestStatus? status,
        CancellationToken cancellationToken)
    {
        var items = await _parkingService.GetChangeRequestsAsync(status, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<VehicleChangeRequestDto>>.Ok(items));
    }

    /// <summary>Approves or rejects a student's vehicle registration or plate-change request with audit history (FR-014).</summary>
    [HttpPost("change-requests/{requestId:guid}/review")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<VehicleChangeRequestDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReviewChangeRequest(
        Guid requestId,
        [FromBody] ReviewVehicleChangeRequest request,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Dữ liệu phê duyệt yêu cầu đổi xe không hợp lệ."));

        try
        {
            var reviewed = await _parkingService.ReviewChangeRequestAsync(requestId, request, GetCurrentUserId(), cancellationToken: cancellationToken);
            return Ok(ApiResponse<VehicleChangeRequestDto>.Ok(
                reviewed,
                request.Approve
                    ? "Đã phê duyệt yêu cầu và cập nhật thông tin xe thành công."
                    : "Đã từ chối yêu cầu đổi thông tin xe."));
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

    /// <summary>Lists monthly parking contracts with optional status and search filters for ParkingStaff.</summary>
    [HttpGet("contracts")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ParkingContractDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetContracts(
        [FromQuery] string? status,
        [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        var contracts = await _parkingService.GetContractsAsync(status, search, cancellationToken: cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ParkingContractDto>>.Ok(contracts));
    }

    /// <summary>Creates a monthly parking contract for an approved student vehicle.</summary>
    [HttpPost("contracts")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<ParkingContractDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateContract(
        [FromBody] CreateParkingContractRequest request,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Thông tin hợp đồng gửi xe không hợp lệ."));

        try
        {
            var created = await _parkingService.CreateContractAsync(request, GetCurrentUserId(), cancellationToken: cancellationToken);
            return StatusCode(StatusCodes.Status201Created,
                ApiResponse<ParkingContractDto>.Ok(created, "Đã khởi tạo hợp đồng gửi xe tháng thành công."));
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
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

    /// <summary>Records physical card/chip return for a CheckoutPendingRefund parking contract (FR-006, T055).</summary>
    [HttpPost("contracts/{contractId:int}/card-chip-return")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<ParkingContractDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordCardChipReturn(
        int contractId,
        [FromBody] CardChipReturnRequest request,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !request.Returned.HasValue)
            return BadRequest(ApiResponse.Fail("Thông tin đối soát thẻ/chip không hợp lệ."));

        try
        {
            var updated = await _parkingService.RecordCardChipReturnAsync(
                contractId,
                request.Returned.Value,
                request.Note,
                GetCurrentUserId(),
                cancellationToken);
            return Ok(ApiResponse<ParkingContractDto>.Ok(updated, "Đã lưu kết quả đối soát thẻ nhựa/vòng chip."));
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

    /// <summary>Records an in-person cash deposit refund at the parking counter after card/chip return (FR-006, T055).</summary>
    [HttpPost("contracts/{contractId:int}/cash-refund")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<ParkingRefundDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordCashRefund(
        int contractId,
        [FromBody] CashRefundRequest request,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Thông tin hoàn tiền cọc không hợp lệ."));

        try
        {
            var refund = await _parkingService.RecordCashRefundAsync(
                contractId,
                request.Amount,
                request.Note,
                GetCurrentUserId(),
                cancellationToken);
            return Ok(ApiResponse<ParkingRefundDto>.Ok(refund, "Đã ghi nhận hoàn cọc tiền mặt tại quầy nhà xe."));
        }
        catch (ArgumentOutOfRangeException ex)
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

    /// <summary>Lists SePay payment exceptions routed to ParkingStaff (MPS cashflow only).</summary>
    [HttpGet("exceptions")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PaymentExceptionDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMpsExceptions(
        [FromQuery] PaymentExceptionStatus? status,
        CancellationToken cancellationToken)
    {
        var items = await _webhookService.GetExceptionsForRoleAsync(ResolveCallerRole(), status, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<PaymentExceptionDto>>.Ok(items));
    }

    /// <summary>Resolves an MPS SePay payment exception with audit notes (FR-016).</summary>
    [HttpPost("exceptions/{exceptionId:guid}/resolve")]
    [Authorize(Policy = "ParkingStaffOrSuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<PaymentExceptionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ResolveMpsException(
        Guid exceptionId,
        [FromBody] ResolvePaymentExceptionRequest request,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Dữ liệu xử lý ngoại lệ MPS không hợp lệ."));

        try
        {
            var resolved = await _webhookService.ResolveExceptionAsync(
                exceptionId,
                request,
                GetCurrentUserId(),
                ResolveCallerRole(),
                cancellationToken);
            return Ok(ApiResponse<PaymentExceptionDto>.Ok(resolved, "Đã cập nhật kết quả đối soát ngoại lệ MPS."));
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
        if (User.IsInRole(UserRole.ParkingStaff.ToString())) return UserRole.ParkingStaff;
        if (User.IsInRole(UserRole.Warden.ToString())) return UserRole.Warden;
        return UserRole.Student;
    }
}
