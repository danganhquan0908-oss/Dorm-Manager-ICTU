using System.Security.Claims;
using System.Security.Cryptography;
using DormFix.Application.Interfaces;
using DormFix.Application.DTOs.Common;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Middlewares;

/// <summary>Rejects revoked/inactive JWTs and limits first-login tokens to the password-change flow.</summary>
public sealed class SecurityStampValidationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IServiceScopeFactory scopeFactory)
    {
        var identity = context.User.Identity;
        if (identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var idClaim = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var stampClaim = context.User.FindFirstValue("security_stamp");
        if (!int.TryParse(idClaim, out var userId) || string.IsNullOrWhiteSpace(stampClaim))
        {
            await RejectAsync(context, StatusCodes.Status401Unauthorized, "Phiên đăng nhập không hợp lệ.");
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var studentStore = scope.ServiceProvider.GetRequiredService<IStudentAccountStore>();
        var isSourceStudent = studentStore.IsEnabled && context.User.IsInRole(UserRole.Student.ToString());
        UserStatus? accountStatus;
        string? accountSecurityStamp;
        if (isSourceStudent)
        {
            var account = await studentStore.FindByIdAsync(userId, context.RequestAborted);
            accountStatus = account?.Status;
            accountSecurityStamp = account?.SecurityStamp;
        }
        else
        {
            var account = await scope.ServiceProvider.GetRequiredService<DormFixDbContext>().Users.AsNoTracking()
                .Where(user => user.Id == userId)
                .Select(user => new { user.Status, user.SecurityStamp })
                .FirstOrDefaultAsync(context.RequestAborted);
            accountStatus = account?.Status;
            accountSecurityStamp = account?.SecurityStamp;
        }

        if (accountStatus != UserStatus.Active || string.IsNullOrWhiteSpace(accountSecurityStamp) || !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(stampClaim), System.Text.Encoding.UTF8.GetBytes(accountSecurityStamp)))
        {
            await RejectAsync(context, StatusCodes.Status401Unauthorized, "Phiên đăng nhập đã bị thu hồi hoặc tài khoản không hoạt động.");
            return;
        }

        var mustChangePassword = string.Equals(context.User.FindFirstValue("must_change_password"), "true", StringComparison.OrdinalIgnoreCase);
        var path = context.Request.Path;
        var passwordFlowAllowed = path.StartsWithSegments("/api/auth/change-password")
            || path.StartsWithSegments("/api/auth/me")
            || path.StartsWithSegments("/api/auth/logout");
        if (mustChangePassword && !passwordFlowAllowed)
        {
            await RejectAsync(context, StatusCodes.Status403Forbidden, "Đổi mật khẩu bắt buộc trước khi sử dụng hệ thống.");
            return;
        }

        await next(context);
    }

    private static async Task RejectAsync(HttpContext context, int statusCode, string message)
    {
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(ApiResponse.Fail(message), context.RequestAborted);
    }
}
