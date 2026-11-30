using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DormFix.Infrastructure.Data;

/// <summary>
/// Seeds only non-personal reference data and an optional environment-provisioned first Warden.
/// No demo resident identities or inferred room topology are created.
/// </summary>
public static class DbInitializer
{
    public static async Task SeedAsync(
        DormFixDbContext context,
        IPasswordHasher passwordHasher,
        IConfiguration configuration,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(passwordHasher);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!await context.EquipmentCategories.AnyAsync(cancellationToken))
        {
            var categories = new List<EquipmentCategory>
            {
                new() { Name = "Điện", DefaultPriority = PriorityLevel.High, IsActive = true },
                new() { Name = "Nước", DefaultPriority = PriorityLevel.High, IsActive = true },
                new() { Name = "Mộc/Cửa", DefaultPriority = PriorityLevel.Normal, IsActive = true },
                new() { Name = "Khác", DefaultPriority = PriorityLevel.Normal, IsActive = true }
            };
            await context.EquipmentCategories.AddRangeAsync(categories, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }

        if (!await context.TriageKeywords.AnyAsync(cancellationToken))
        {
            var keywords = new List<TriageKeyword>
            {
                new() { Keyword = "chập điện", TargetPriority = PriorityLevel.Critical, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "cháy", TargetPriority = PriorityLevel.Critical, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "khói độc", TargetPriority = PriorityLevel.Critical, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "kẹt thang", TargetPriority = PriorityLevel.Critical, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "rò điện", TargetPriority = PriorityLevel.Critical, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "bốc khói", TargetPriority = PriorityLevel.Critical, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "mất nước", TargetPriority = PriorityLevel.High, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "rò rỉ", TargetPriority = PriorityLevel.High, IsNegativeMatch = false, IsActive = true },
                new() { Keyword = "mất điện", TargetPriority = PriorityLevel.High, IsNegativeMatch = false, IsActive = true }
            };
            await context.TriageKeywords.AddRangeAsync(keywords, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }

        var wardenCode = configuration["Bootstrap:WardenLoginCode"]?.Trim();
        var wardenPassword = configuration["Bootstrap:WardenPassword"];
        if (!string.IsNullOrWhiteSpace(wardenCode) && !string.IsNullOrWhiteSpace(wardenPassword)
            && !await context.Users.AnyAsync(user => user.StudentCode == wardenCode, cancellationToken))
        {
            await context.Users.AddAsync(new User
            {
                StudentCode = wardenCode,
                FullName = configuration["Bootstrap:WardenFullName"]?.Trim() ?? "Quản sinh",
                PasswordHash = passwordHasher.HashPassword(wardenPassword),
                Role = UserRole.Warden,
                Status = UserStatus.Active,
                MustChangePassword = true,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTime.UtcNow
            }, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            logger?.LogInformation("Provisioned the initial Warden from environment configuration; a password change is required.");
        }

        var parkingCode = configuration["Bootstrap:ParkingStaffLoginCode"]?.Trim();
        var parkingPassword = configuration["Bootstrap:ParkingStaffPassword"];
        if (!string.IsNullOrWhiteSpace(parkingCode) && !string.IsNullOrWhiteSpace(parkingPassword)
            && !await context.Users.AnyAsync(user => user.StudentCode == parkingCode, cancellationToken))
        {
            await context.Users.AddAsync(new User
            {
                StudentCode = parkingCode,
                FullName = configuration["Bootstrap:ParkingStaffFullName"]?.Trim() ?? "Nhân viên quản lý Nhà xe",
                PasswordHash = passwordHasher.HashPassword(parkingPassword),
                Role = UserRole.ParkingStaff,
                Status = UserStatus.Active,
                MustChangePassword = true,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTime.UtcNow
            }, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
            logger?.LogInformation("Provisioned the initial ParkingStaff account from environment configuration; a password change is required.");
        }
    }
}
