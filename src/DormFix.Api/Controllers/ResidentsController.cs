using System.Security.Claims;
using DormFix.Application.DTOs.Common;
using DormFix.Application.DTOs.Residents;
using DormFix.Application.Services;
using DormFix.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DormFix.Api.Controllers;

[ApiController]
[Route("api/residents")]
[Authorize]
public sealed class ResidentsController : ControllerBase
{
    private const long MaximumWorkbookBytes = 10 * 1024 * 1024;
    private readonly ResidentImportService _residents;

    public ResidentsController(ResidentImportService residents) => _residents = residents;

    /// <summary>Lists dormitory buildings (A1-A11) and basic capacity info.</summary>
    [HttpGet("buildings")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<BuildingSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBuildings(CancellationToken cancellationToken)
    {
        var buildings = await _residents.GetBuildingsAsync(cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<BuildingSummaryDto>>.Ok(buildings));
    }

    /// <summary>Searches residents across buildings by student name, MSSV, room number, phone or CCCD.</summary>
    [HttpGet("search")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ResidentSearchResultDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SearchResidents([FromQuery] string? query, CancellationToken cancellationToken)
    {
        var results = await _residents.SearchResidentsAsync(query ?? string.Empty, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<ResidentSearchResultDto>>.Ok(results));
    }

    /// <summary>Downloads a sample Excel template (.xlsx) for resident imports.</summary>
    [HttpGet("template")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public IActionResult DownloadTemplate()
    {
        var bytes = ResidentImportService.GenerateSampleWorkbook();
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Mau_Danh_Sach_Cu_Dan_A1_A11.xlsx");
    }

    /// <summary>Looks up a resident profile for Warden support and password recovery.</summary>
    [HttpGet("{studentCode}")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<ResidentProfileDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetResident(string studentCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(studentCode) || studentCode.Length > 20)
            return BadRequest(ApiResponse.Fail("MSSV không hợp lệ."));
        var resident = await _residents.GetResidentAsync(studentCode, cancellationToken);
        return resident is null
            ? NotFound(ApiResponse.Fail("Không tìm thấy hồ sơ sinh viên."))
            : Ok(ApiResponse<ResidentProfileDto>.Ok(resident));
    }

    /// <summary>Validates a residency workbook without writing resident records.</summary>
    [HttpPost("import-preview")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [RequestSizeLimit(MaximumWorkbookBytes)]
    [ProducesResponseType(typeof(ApiResponse<ResidentImportPreviewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PreviewImport([FromForm] IFormFile workbook, CancellationToken cancellationToken)
    {
        var error = ValidateWorkbook(workbook);
        if (error is not null) return BadRequest(ApiResponse.Fail(error));

        try
        {
            await using var stream = workbook.OpenReadStream();
            var preview = await _residents.PreviewAsync(stream, cancellationToken);
            return Ok(ApiResponse<ResidentImportPreviewDto>.Ok(preview));
        }
        catch (InvalidDataException ex)
        {
            return BadRequest(ApiResponse.Fail(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Revalidates and imports a complete workbook atomically after Warden confirmation.</summary>
    [HttpPost("import-commit")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [RequestSizeLimit(MaximumWorkbookBytes)]
    [ProducesResponseType(typeof(ApiResponse<ResidentImportCommitResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CommitImport([FromForm] IFormFile workbook, CancellationToken cancellationToken)
    {
        var error = ValidateWorkbook(workbook);
        if (error is not null) return BadRequest(ApiResponse.Fail(error));
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không hợp lệ."));

        try
        {
            await using var stream = workbook.OpenReadStream();
            var result = await _residents.CommitAsync(stream, userId, cancellationToken);
            return Ok(ApiResponse<ResidentImportCommitResult>.Ok(result,
                $"Đã import {result.CreatedRows} sinh viên mới và cập nhật {result.UpdatedRows} hồ sơ."));
        }
        catch (ResidentImportValidationException ex)
        {
            return BadRequest(ApiResponse<ResidentImportPreviewDto>.Ok(ex.Preview, "Batch có lỗi; không có hồ sơ nào được lưu."));
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
        catch (KeyNotFoundException ex)
        {
            return Conflict(ApiResponse.Fail(ex.Message));
        }
    }

    /// <summary>Imports Excel roster directly or delegates to CommitImport.</summary>
    [HttpPost("import-excel")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [RequestSizeLimit(MaximumWorkbookBytes)]
    [ProducesResponseType(typeof(ApiResponse<ResidentImportCommitResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> ImportExcel([FromForm] IFormFile workbook, CancellationToken cancellationToken)
        => CommitImport(workbook, cancellationToken);

    /// <summary>Gets the building and floor room map with current occupancy.</summary>
    [HttpGet("buildings/{buildingCode}/rooms")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RoomMapDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRoomMap(string buildingCode, [FromQuery] int? floor, CancellationToken cancellationToken)
    {
        if (floor is < 0 or > 100) return BadRequest(ApiResponse.Fail("Tầng không hợp lệ."));
        var rooms = await _residents.GetRoomMapAsync(buildingCode, floor, cancellationToken);
        return Ok(ApiResponse<IReadOnlyList<RoomMapDto>>.Ok(rooms));
    }

    /// <summary>Transfers a resident to a room with capacity and gender checks.</summary>
    [HttpPost("transfer")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Transfer([FromBody] TransferResidentRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu chuyển phòng không hợp lệ."));
        try
        {
            await _residents.TransferAsync(request.StudentCode, request.TargetRoomId, request.Reason, cancellationToken);
            return Ok(ApiResponse.Ok("Đã chuyển phòng và lưu lịch sử phân công."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return Conflict(ApiResponse.Fail(ex.Message)); }
    }

    /// <summary>Checks a resident out, revokes existing sessions, and flags any parking contract for refund.</summary>
    [HttpPost("checkout")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Checkout([FromBody] CheckoutResidentRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu trả phòng không hợp lệ."));
        if (!TryGetCurrentUserId(out var actorId)) return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không hợp lệ."));
        try
        {
            await _residents.CheckoutAsync(request.StudentCode, request.CheckoutDate ?? DateOnly.FromDateTime(DateTime.UtcNow), request.InspectionNote, actorId, cancellationToken);
            return Ok(ApiResponse.Ok("Đã khóa quyền cư dân, kết thúc phân công phòng và đánh dấu vé xe chờ hoàn cọc."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return Conflict(ApiResponse.Fail(ex.Message)); }
    }

    /// <summary>Records physical card/chip return separately from the resident checkout.</summary>
    [HttpPost("parking-contracts/{contractId:int}/card-chip-return")]
    [Authorize(Roles = "ParkingStaff,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordCardChipReturn(int contractId, [FromBody] CardChipReturnRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Thông tin đối soát thẻ/chip không hợp lệ."));
        if (!TryGetCurrentUserId(out var actorId)) return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không hợp lệ."));
        try
        {
            await _residents.RecordCardChipReturnAsync(contractId, request.Returned!.Value, request.Note, actorId, cancellationToken);
            return Ok(ApiResponse.Ok("Đã lưu kết quả đối soát thẻ/chip."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return Conflict(ApiResponse.Fail(ex.Message)); }
    }

    /// <summary>Records the cash refund after ParkingStaff confirms card/chip reconciliation.</summary>
    [HttpPost("parking-contracts/{contractId:int}/cash-refund")]
    [Authorize(Roles = "ParkingStaff,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordCashRefund(int contractId, [FromBody] CashRefundRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Thông tin hoàn tiền không hợp lệ."));
        if (!TryGetCurrentUserId(out var actorId)) return Unauthorized(ApiResponse.Fail("Phiên đăng nhập không hợp lệ."));
        try
        {
            await _residents.RecordCashRefundAsync(contractId, request.Amount, request.Note, actorId, cancellationToken);
            return Ok(ApiResponse.Ok("Đã lưu số tiền hoàn cọc tiền mặt."));
        }
        catch (KeyNotFoundException ex) { return NotFound(ApiResponse.Fail(ex.Message)); }
        catch (InvalidOperationException ex) { return Conflict(ApiResponse.Fail(ex.Message)); }
        catch (ArgumentOutOfRangeException ex) { return BadRequest(ApiResponse.Fail(ex.Message)); }
    }

    private static string? ValidateWorkbook(IFormFile? workbook)
    {
        if (workbook is null || workbook.Length == 0) return "Vui lòng chọn tệp Excel .xlsx.";
        if (workbook.Length > MaximumWorkbookBytes) return "Tệp Excel vượt quá giới hạn 10 MB.";
        if (!string.Equals(Path.GetExtension(workbook.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase)) return "Chỉ chấp nhận tệp .xlsx.";
        return null;
    }

    private bool TryGetCurrentUserId(out int userId) => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);
}
