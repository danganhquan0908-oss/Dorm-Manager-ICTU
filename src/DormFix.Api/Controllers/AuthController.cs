using System.Security.Claims;
using DormFix.Api.Services;
using DormFix.Application.DTOs.Auth;
using DormFix.Application.DTOs.Common;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AuthController : ControllerBase
{
    private readonly DormFixDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenService _tokenService;
    private readonly IStudentAccountStore _studentAccounts;
    private readonly LoginAttemptTracker _loginAttemptTracker;
    private readonly ILogger<AuthController> _logger;
    private readonly bool _credentialIssuanceApproved;

    public AuthController(
        DormFixDbContext context,
        IPasswordHasher passwordHasher,
        ITokenService tokenService,
        IStudentAccountStore studentAccounts,
        LoginAttemptTracker loginAttemptTracker,
        IConfiguration configuration,
        ILogger<AuthController> logger)
    {
        _context = context;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _studentAccounts = studentAccounts;
        _loginAttemptTracker = loginAttemptTracker;
        _credentialIssuanceApproved = configuration.GetValue<bool>("Security:CredentialIssuanceApproved");
        _logger = logger;
    }

    /// <summary>Authenticates an active student or staff account and issues a revocable JWT.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<LoginResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu đăng nhập không hợp lệ."));

        var normalizedCode = request.StudentCode.Trim();
        var clientAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var attemptKey = $"{clientAddress}:{normalizedCode.ToUpperInvariant()}";
        if (_loginAttemptTracker.TryGetRemainingLockout(attemptKey, out var remainingLockout))
        {
            Response.Headers["Retry-After"] = Math.Max(1, (int)Math.Ceiling(remainingLockout.TotalSeconds)).ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests,
                ApiResponse.Fail("Bạn đã đăng nhập sai quá nhiều lần. Vui lòng thử lại sau."));
        }

        var sourceStudent = await _studentAccounts.FindByCodeAsync(normalizedCode, cancellationToken);
        var usesStudentSource = sourceStudent is not null;
        var user = sourceStudent;
        if (user is null)
        {
            var accounts = _context.Users.Where(account =>
                account.StudentCode.ToLower() == normalizedCode.ToLower());
            if (_studentAccounts.IsEnabled)
            {
                accounts = accounts.Where(account => account.Role != UserRole.Student);
            }

            user = await accounts.FirstOrDefaultAsync(cancellationToken);
        }
        var validCredentials = user is not null
            && user.Status == UserStatus.Active
            && _passwordHasher.VerifyPassword(request.Password, user.PasswordHash);
        if (!validCredentials || user is null)
        {
            _loginAttemptTracker.RecordFailure(attemptKey);
            _logger.LogWarning("Rejected login for account suffix {AccountSuffix}", MaskAccountCode(normalizedCode));
            return Unauthorized(ApiResponse.Fail("MSSV/mã nhân viên hoặc mật khẩu không chính xác, hoặc tài khoản không hoạt động."));
        }

        _loginAttemptTracker.RecordSuccess(attemptKey);
        var assignment = user.Role == UserRole.Student
            ? usesStudentSource
                ? await _studentAccounts.GetActiveAssignmentAsync(user.StudentCode, cancellationToken)
                : await _context.RoomAssignments
                .Include(item => item.Room)
                    .ThenInclude(room => room!.Building)
                .FirstOrDefaultAsync(item => item.StudentMssv == user.StudentCode && item.Status == RoomAssignmentStatus.Active, cancellationToken)
            : null;

        var (token, expiresAt) = _tokenService.GenerateToken(user);
        var response = MapLoginResponse(user, assignment, token, expiresAt);
        _logger.LogInformation("Account suffix {AccountSuffix} ({Role}) logged in.", MaskAccountCode(user.StudentCode), user.Role);
        return Ok(ApiResponse<LoginResponse>.Ok(response, "Đăng nhập thành công."));
    }

    /// <summary>Returns the profile and currently active RoomAssignment for the authenticated account.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<CurrentUserDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetCurrentUser(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Fail("Phiên làm việc không hợp lệ."));
        if (_studentAccounts.IsEnabled && User.IsInRole(UserRole.Student.ToString()))
        {
            var sourceStudent = await _studentAccounts.FindByIdAsync(userId, cancellationToken);
            if (sourceStudent is null || sourceStudent.Status != UserStatus.Active)
                return Unauthorized(ApiResponse.Fail("Tài khoản không còn hoạt động."));
            var sourceAssignment = await _studentAccounts.GetActiveAssignmentAsync(sourceStudent.StudentCode, cancellationToken);
            return Ok(ApiResponse<CurrentUserDto>.Ok(MapCurrentUser(sourceStudent, sourceAssignment)));
        }

        var user = await _context.Users.FirstOrDefaultAsync(account => account.Id == userId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active)
            return Unauthorized(ApiResponse.Fail("Tài khoản không còn hoạt động."));

        var assignment = await GetActiveAssignmentAsync(user, cancellationToken);
        return Ok(ApiResponse<CurrentUserDto>.Ok(MapCurrentUser(user, assignment)));
    }

    /// <summary>Changes the password and rotates the security stamp, invalidating previous JWTs.</summary>
    [HttpPost("change-password")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<LoginResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Mật khẩu mới phải dài ít nhất 12 ký tự."));
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Fail("Phiên làm việc không hợp lệ."));

        var usesStudentSource = _studentAccounts.IsEnabled && User.IsInRole(UserRole.Student.ToString());
        var user = usesStudentSource
            ? await _studentAccounts.FindByIdAsync(userId, cancellationToken)
            : await _context.Users.FirstOrDefaultAsync(account => account.Id == userId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active) return Unauthorized(ApiResponse.Fail("Tài khoản không còn hoạt động."));
        if (!_passwordHasher.VerifyPassword(request.CurrentPassword, user.PasswordHash))
            return BadRequest(ApiResponse.Fail("Mật khẩu hiện tại không chính xác."));
        if (!IsStrongPassword(request.NewPassword) || request.NewPassword == request.CurrentPassword)
            return BadRequest(ApiResponse.Fail("Mật khẩu mới cần có ít nhất 12 ký tự, gồm chữ hoa, chữ thường, số và ký tự đặc biệt; không được trùng mật khẩu hiện tại."));

        var previousSecurityStamp = user.SecurityStamp;
        var passwordHash = _passwordHasher.HashPassword(request.NewPassword);
        var newSecurityStamp = Guid.NewGuid().ToString("N");
        if (usesStudentSource)
        {
            var updated = await _studentAccounts.UpdateSecurityAsync(
                user.Id, previousSecurityStamp, passwordHash, false, newSecurityStamp, cancellationToken);
            if (!updated) return Conflict(ApiResponse.Fail("Tài khoản vừa được cập nhật. Vui lòng đăng nhập lại."));
            user.PasswordHash = passwordHash;
            user.MustChangePassword = false;
            user.SecurityStamp = newSecurityStamp;
        }
        else
        {
            user.PasswordHash = passwordHash;
            user.MustChangePassword = false;
            user.SecurityStamp = newSecurityStamp;
            await _context.SaveChangesAsync(cancellationToken);
        }

        var assignment = usesStudentSource
            ? await _studentAccounts.GetActiveAssignmentAsync(user.StudentCode, cancellationToken)
            : await GetActiveAssignmentAsync(user, cancellationToken);
        var (token, expiresAt) = _tokenService.GenerateToken(user);
        return Ok(ApiResponse<LoginResponse>.Ok(MapLoginResponse(user, assignment, token, expiresAt), "Đã đổi mật khẩu. Vui lòng dùng phiên mới."));
    }

    /// <summary>Revokes all existing sessions for the current account.</summary>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Fail("Phiên làm việc không hợp lệ."));
        var usesStudentSource = _studentAccounts.IsEnabled && User.IsInRole(UserRole.Student.ToString());
        var user = usesStudentSource
            ? await _studentAccounts.FindByIdAsync(userId, cancellationToken)
            : await _context.Users.FirstOrDefaultAsync(account => account.Id == userId, cancellationToken);
        if (user is null) return Unauthorized(ApiResponse.Fail("Tài khoản không còn hoạt động."));
        var updated = usesStudentSource
            ? await _studentAccounts.UpdateSecurityAsync(user.Id, user.SecurityStamp, user.PasswordHash,
                user.MustChangePassword, Guid.NewGuid().ToString("N"), cancellationToken)
            : false;
        if (usesStudentSource)
        {
            if (!updated) return Conflict(ApiResponse.Fail("Phiên đăng nhập vừa thay đổi. Vui lòng thử lại."));
        }
        else
        {
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            await _context.SaveChangesAsync(cancellationToken);
        }
        return Ok(ApiResponse.Ok("Đã đăng xuất và thu hồi các phiên đăng nhập cũ."));
    }

    /// <summary>Resets a student's password. The password is never returned in the response.</summary>
    [HttpPost("reset-password")]
    [Authorize(Roles = "Warden,SuperAdmin")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ApiResponse.Fail("Dữ liệu không hợp lệ."));
        if (!_credentialIssuanceApproved)
            return Conflict(ApiResponse.Fail("Chưa có phê duyệt Security owner cho việc phát hành mật khẩu tạm thời."));
        if (!IsStrongPassword(request.NewPassword))
            return BadRequest(ApiResponse.Fail("Mật khẩu mới cần có chữ hoa, chữ thường, số và ký tự đặc biệt."));
        var normalizedCode = request.StudentCode.Trim();
        var sourceStudent = await _studentAccounts.FindByCodeAsync(normalizedCode, cancellationToken);
        var usesStudentSource = sourceStudent is not null;
        var student = sourceStudent ?? await _context.Users.FirstOrDefaultAsync(
            account => account.StudentCode.ToLower() == normalizedCode.ToLower() && account.Role == UserRole.Student,
            cancellationToken);
        if (student is null) return NotFound(ApiResponse.Fail("Không tìm thấy sinh viên."));
        if (student.Status != UserStatus.Active) return Conflict(ApiResponse.Fail("Chỉ tài khoản sinh viên đang hoạt động mới được reset mật khẩu."));

        var oldStamp = student.SecurityStamp;
        var resetHash = _passwordHasher.HashPassword(request.NewPassword);
        var resetStamp = Guid.NewGuid().ToString("N");
        if (usesStudentSource)
        {
            var updated = await _studentAccounts.UpdateSecurityAsync(
                student.Id, oldStamp, resetHash, true, resetStamp, cancellationToken);
            if (!updated) return Conflict(ApiResponse.Fail("Tài khoản vừa được cập nhật. Vui lòng tải lại hồ sơ."));
        }
        else
        {
            student.PasswordHash = resetHash;
            student.MustChangePassword = true;
            student.SecurityStamp = resetStamp;
            await _context.SaveChangesAsync(cancellationToken);
        }
        _logger.LogInformation("Password reset for account suffix {AccountSuffix} by Warden.", MaskAccountCode(student.StudentCode));
        return Ok(ApiResponse.Ok("Đã đặt lại mật khẩu. Hãy chuyển thông tin mật khẩu qua kênh bảo mật đã được phê duyệt."));
    }

    private async Task<RoomAssignment?> GetActiveAssignmentAsync(User user, CancellationToken cancellationToken)
    {
        if (user.Role != UserRole.Student) return null;
        return await _context.RoomAssignments
            .Include(item => item.Room)
                .ThenInclude(room => room!.Building)
            .FirstOrDefaultAsync(item => item.StudentMssv == user.StudentCode && item.Status == RoomAssignmentStatus.Active, cancellationToken);
    }

    private bool TryGetCurrentUserId(out int userId) => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private static LoginResponse MapLoginResponse(User user, RoomAssignment? assignment, string token, DateTime expiresAt) => new()
    {
        Token = token,
        ExpiresAt = expiresAt,
        UserId = user.Id,
        StudentCode = user.StudentCode,
        FullName = user.FullName,
        Role = user.Role,
        MustChangePassword = user.MustChangePassword,
        RoomId = assignment?.RoomId,
        RoomNumber = assignment?.Room?.RoomNumber,
        BuildingCode = assignment?.Room?.Building?.Code,
        BuildingName = assignment?.Room?.Building?.Name,
        Floor = assignment?.Room?.Floor,
        Phone = user.Phone,
        Email = user.Email
    };

    private static CurrentUserDto MapCurrentUser(User user, RoomAssignment? assignment) => new()
    {
        Id = user.Id,
        StudentCode = user.StudentCode,
        FullName = user.FullName,
        Role = user.Role,
        Status = user.Status,
        MustChangePassword = user.MustChangePassword,
        RoomId = assignment?.RoomId,
        RoomNumber = assignment?.Room?.RoomNumber,
        Floor = assignment?.Room?.Floor,
        BuildingId = assignment?.Room?.BuildingId,
        BuildingCode = assignment?.Room?.Building?.Code,
        BuildingName = assignment?.Room?.Building?.Name,
        Phone = user.Phone
    };

    private static bool IsStrongPassword(string password) => password.Length >= 12
        && password.Any(char.IsUpper)
        && password.Any(char.IsLower)
        && password.Any(char.IsDigit)
        && password.Any(character => !char.IsLetterOrDigit(character));

    private static string MaskAccountCode(string code) => code.Length <= 3 ? "***" : $"***{code[^3..]}";
}
