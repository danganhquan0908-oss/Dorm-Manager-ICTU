using System.Security.Claims;
using System.Security.Cryptography;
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
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;

namespace DormFix.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AuthController : ControllerBase
{
    private static readonly TimeSpan MicrosoftStateTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MicrosoftExchangeCodeTtl = TimeSpan.FromSeconds(30);

    private readonly DormFixDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenService _tokenService;
    private readonly IStudentAccountStore _studentAccounts;
    private readonly LoginAttemptTracker _loginAttemptTracker;
    private readonly IMicrosoftSsoService _microsoftSso;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<AuthController> _logger;
    private readonly IConfiguration? _configuration;

    public AuthController(
        DormFixDbContext context,
        IPasswordHasher passwordHasher,
        ITokenService tokenService,
        IStudentAccountStore studentAccounts,
        LoginAttemptTracker loginAttemptTracker,
        IMicrosoftSsoService microsoftSso,
        IMemoryCache memoryCache,
        ILogger<AuthController> logger,
        IConfiguration? configuration = null)
    {
        _context = context;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _studentAccounts = studentAccounts;
        _loginAttemptTracker = loginAttemptTracker;
        _microsoftSso = microsoftSso;
        _memoryCache = memoryCache;
        _logger = logger;
        _configuration = configuration;
    }

    private sealed record PendingMicrosoftAuthState(string Nonce, string CodeVerifier, string RedirectUri, bool ReturnToMobile);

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

    /// <summary>Returns whether Microsoft Entra ID SSO is configured on this server.</summary>
    [HttpGet("microsoft/config")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<MicrosoftSsoConfigResponse>), StatusCodes.Status200OK)]
    public IActionResult GetMicrosoftSsoConfig()
    {
        var rawFormUrl = _configuration?["Residency:VerificationFormUrl"]?.Trim();
        var verificationFormUrl = Uri.TryCreate(rawFormUrl, UriKind.Absolute, out var parsedUri)
            && (parsedUri.Scheme == Uri.UriSchemeHttp || parsedUri.Scheme == Uri.UriSchemeHttps)
            ? parsedUri.AbsoluteUri
            : null;
        var config = new MicrosoftSsoConfigResponse(
            _microsoftSso.IsConfigured,
            _microsoftSso.StudentEmailDomain,
            verificationFormUrl);
        return Ok(ApiResponse<MicrosoftSsoConfigResponse>.Ok(config));
    }

    /// <summary>Starts the Microsoft Entra ID OAuth 2.0 + PKCE login flow.</summary>
    [HttpGet("microsoft/login")]
    [AllowAnonymous]
    public IActionResult StartMicrosoftLogin([FromQuery] string? client = null)
    {
        var returnToMobile = string.Equals(client, "mobile", StringComparison.OrdinalIgnoreCase);
        if (!_microsoftSso.IsConfigured)
            return Redirect(BuildSsoClientRedirect(returnToMobile, "sso_error=not_configured"));

        var redirectUri = BuildMicrosoftRedirectUri();
        var authRequest = _microsoftSso.CreateAuthorizationRequest(redirectUri);
        _memoryCache.Set(
            GetMicrosoftStateCacheKey(authRequest.State),
            new PendingMicrosoftAuthState(authRequest.Nonce, authRequest.CodeVerifier, redirectUri, returnToMobile),
            MicrosoftStateTtl);

        return Redirect(authRequest.AuthorizationUrl);
    }

    /// <summary>Handles the Microsoft OAuth 2.0 callback, verifies residency in KTX, and issues a short-lived exchange code.</summary>
    [HttpGet("microsoft/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> MicrosoftCallback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery(Name = "error_description")] string? errorDescription,
        CancellationToken cancellationToken)
    {
        PendingMicrosoftAuthState? pendingState = null;
        if (!string.IsNullOrWhiteSpace(state))
        {
            var peekKey = GetMicrosoftStateCacheKey(state.Trim());
            _memoryCache.TryGetValue(peekKey, out pendingState);
        }

        var returnToMobile = pendingState?.ReturnToMobile == true;

        if (!string.IsNullOrWhiteSpace(error))
        {
            if (!string.IsNullOrWhiteSpace(state))
                _memoryCache.Remove(GetMicrosoftStateCacheKey(state.Trim()));
            var mappedError = MapProviderCallbackError(error, errorDescription);
            _logger.LogWarning("Microsoft SSO callback returned error {ProviderError}.", error);
            return Redirect(BuildSsoClientRedirect(returnToMobile, $"sso_error={mappedError}"));
        }

        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            return Redirect(BuildSsoClientRedirect(returnToMobile, "sso_error=invalid_state"));

        var stateKey = GetMicrosoftStateCacheKey(state.Trim());
        if (pendingState is null)
            return Redirect(BuildSsoClientRedirect(false, "sso_error=invalid_state"));
        _memoryCache.Remove(stateKey);

        MicrosoftIdentity identity;
        try
        {
            identity = await _microsoftSso.ExchangeCodeAndValidateAsync(
                code.Trim(),
                pendingState.RedirectUri,
                pendingState.CodeVerifier,
                pendingState.Nonce,
                cancellationToken);
        }
        catch (MicrosoftSsoException ex)
        {
            _logger.LogWarning("Microsoft SSO validation rejected with code {ErrorCode}.", ex.ErrorCode);
            return Redirect(BuildSsoClientRedirect(returnToMobile, $"sso_error={Uri.EscapeDataString(ex.ErrorCode)}"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while completing Microsoft SSO callback.");
            return Redirect(BuildSsoClientRedirect(returnToMobile, "sso_error=provider_error"));
        }

        var (user, usesStudentSource) = await FindUserForMicrosoftIdentityAsync(identity, cancellationToken);
        if (user is null)
        {
            _logger.LogWarning("Microsoft SSO login denied: no matching KTX resident record found.");
            return Redirect(BuildSsoClientRedirect(returnToMobile, "sso_error=not_resident"));
        }

        if (user.Status != UserStatus.Active)
        {
            _logger.LogWarning("Microsoft SSO login denied for inactive account suffix {AccountSuffix}.", MaskAccountCode(user.StudentCode));
            return Redirect(BuildSsoClientRedirect(returnToMobile, "sso_error=inactive_account"));
        }

        var assignment = user.Role == UserRole.Student
            ? usesStudentSource
                ? await _studentAccounts.GetActiveAssignmentAsync(user.StudentCode, cancellationToken)
                : await GetActiveAssignmentAsync(user, cancellationToken)
            : null;
        if (user.Role == UserRole.Student && assignment is null)
        {
            _logger.LogWarning("Microsoft SSO login denied: account suffix {AccountSuffix} has no active room assignment.", MaskAccountCode(user.StudentCode));
            return Redirect(BuildSsoClientRedirect(returnToMobile, "sso_error=no_active_room"));
        }

        var (token, expiresAt) = _tokenService.GenerateToken(user, bypassPasswordChange: true);
        var loginResponse = MapLoginResponse(user, assignment, token, expiresAt, isSsoSession: true);

        var exchangeCode = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _memoryCache.Set(GetMicrosoftExchangeCacheKey(exchangeCode), loginResponse, MicrosoftExchangeCodeTtl);

        _logger.LogInformation("Account suffix {AccountSuffix} ({Role}) logged in via Microsoft SSO.", MaskAccountCode(user.StudentCode), user.Role);
        return Redirect(BuildSsoClientRedirect(returnToMobile, $"sso_code={Uri.EscapeDataString(exchangeCode)}"));
    }

    private static string BuildSsoClientRedirect(bool returnToMobile, string fragment) =>
        returnToMobile ? $"dormfix://auth/#{fragment}" : $"/#{fragment}";

    /// <summary>Exchanges a short-lived one-time Microsoft SSO code for a revocable DormFix JWT session.</summary>
    [HttpPost("microsoft/exchange")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<LoginResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public IActionResult ExchangeMicrosoftCode([FromBody] MicrosoftExchangeRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ApiResponse.Fail("Mã xác thực Microsoft không hợp lệ."));

        var exchangeKey = GetMicrosoftExchangeCacheKey(request.Code.Trim());
        if (!_memoryCache.TryGetValue(exchangeKey, out LoginResponse? loginResponse) || loginResponse is null)
            return Unauthorized(ApiResponse.Fail("Phiên đăng nhập Microsoft đã hết hạn hoặc đã được sử dụng. Vui lòng đăng nhập lại."));

        _memoryCache.Remove(exchangeKey);
        return Ok(ApiResponse<LoginResponse>.Ok(loginResponse, "Đăng nhập bằng email Microsoft thành công."));
    }

    /// <summary>Returns the profile and currently active RoomAssignment for the authenticated account.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<CurrentUserDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetCurrentUser(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId)) return Unauthorized(ApiResponse.Fail("Phiên làm việc không hợp lệ."));
        var isSsoSession = string.Equals(User.FindFirstValue("auth_method"), "microsoft", StringComparison.OrdinalIgnoreCase);
        if (_studentAccounts.IsEnabled && User.IsInRole(UserRole.Student.ToString()))
        {
            var sourceStudent = await _studentAccounts.FindByIdAsync(userId, cancellationToken);
            if (sourceStudent is null || sourceStudent.Status != UserStatus.Active)
                return Unauthorized(ApiResponse.Fail("Tài khoản không còn hoạt động."));
            var sourceAssignment = await _studentAccounts.GetActiveAssignmentAsync(sourceStudent.StudentCode, cancellationToken);
            return Ok(ApiResponse<CurrentUserDto>.Ok(MapCurrentUser(sourceStudent, sourceAssignment, isSsoSession)));
        }

        var user = await _context.Users.FirstOrDefaultAsync(account => account.Id == userId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active)
            return Unauthorized(ApiResponse.Fail("Tài khoản không còn hoạt động."));

        var assignment = await GetActiveAssignmentAsync(user, cancellationToken);
        return Ok(ApiResponse<CurrentUserDto>.Ok(MapCurrentUser(user, assignment, isSsoSession)));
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

    private async Task<(User? User, bool UsesStudentSource)> FindUserForMicrosoftIdentityAsync(
        MicrosoftIdentity identity,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = identity.Email.Trim().ToLowerInvariant();
        var inferredCode = identity.InferredStudentCode?.Trim();

        if (_studentAccounts.IsEnabled)
        {
            var studentByEmail = await _studentAccounts.FindByEmailAsync(normalizedEmail, cancellationToken);
            if (studentByEmail is not null)
                return (studentByEmail, true);

            if (!string.IsNullOrWhiteSpace(inferredCode))
            {
                var studentByCode = await _studentAccounts.FindByCodeAsync(inferredCode, cancellationToken);
                if (studentByCode is not null)
                    return (studentByCode, true);
            }
        }

        IQueryable<User> accounts = _context.Users;
        if (_studentAccounts.IsEnabled)
        {
            accounts = accounts.Where(account => account.Role != UserRole.Student);
        }

        var userByEmail = await accounts.FirstOrDefaultAsync(
            account => account.Email != null && account.Email.ToLower() == normalizedEmail,
            cancellationToken);
        if (userByEmail is not null)
            return (userByEmail, false);

        if (!string.IsNullOrWhiteSpace(inferredCode))
        {
            var normalizedCode = inferredCode.ToLowerInvariant();
            var userByCode = await accounts.FirstOrDefaultAsync(
                account => account.StudentCode.ToLower() == normalizedCode,
                cancellationToken);
            if (userByCode is not null)
                return (userByCode, false);
        }

        return (null, false);
    }

    private string BuildMicrosoftRedirectUri()
    {
        var hostName = Request.Host.Host;
        var isLoopback = string.Equals(hostName, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(hostName, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(hostName, "::1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(hostName, "[::1]", StringComparison.OrdinalIgnoreCase);
        var scheme = !isLoopback && string.Equals(Request.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            ? Uri.UriSchemeHttps
            : Request.Scheme;
        var host = Request.Host.ToUriComponent();
        var pathBase = Request.PathBase.HasValue ? Request.PathBase.Value : string.Empty;
        return $"{scheme}://{host}{pathBase}{_microsoftSso.CallbackPath}";
    }

    private static string GetMicrosoftStateCacheKey(string state) => $"ms-sso-state:{state}";

    private static string GetMicrosoftExchangeCacheKey(string code) => $"ms-sso-code:{code}";

    private static string MapProviderCallbackError(string error, string? description)
    {
        if (string.Equals(error, "access_denied", StringComparison.OrdinalIgnoreCase))
            return "cancelled";

        if (string.Equals(error, "consent_required", StringComparison.OrdinalIgnoreCase)
            || string.Equals(error, "interaction_required", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(description) && description.Contains("admin", StringComparison.OrdinalIgnoreCase)))
        {
            return "admin_approval_required";
        }

        return "provider_error";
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

    private static LoginResponse MapLoginResponse(
        User user,
        RoomAssignment? assignment,
        string token,
        DateTime expiresAt,
        bool isSsoSession = false) => new()
    {
        Token = token,
        ExpiresAt = expiresAt,
        UserId = user.Id,
        StudentCode = user.StudentCode,
        FullName = user.FullName,
        Role = user.Role,
        MustChangePassword = !isSsoSession && user.MustChangePassword,
        RoomId = assignment?.RoomId,
        RoomNumber = assignment?.Room?.RoomNumber,
        BuildingCode = assignment?.Room?.Building?.Code,
        BuildingName = assignment?.Room?.Building?.Name,
        Floor = assignment?.Room?.Floor,
        Phone = user.Phone,
        Email = user.Email
    };

    private static CurrentUserDto MapCurrentUser(
        User user,
        RoomAssignment? assignment,
        bool isSsoSession = false) => new()
    {
        Id = user.Id,
        StudentCode = user.StudentCode,
        FullName = user.FullName,
        Role = user.Role,
        Status = user.Status,
        MustChangePassword = !isSsoSession && user.MustChangePassword,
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
