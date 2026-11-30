using System.Globalization;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Infrastructure.Services;

public sealed class SqliteStudentAccountStore(StudentAccountsDbContext context) : IStudentAccountStore
{
    public bool IsEnabled => true;

    public async Task<User?> FindByCodeAsync(string studentCode, CancellationToken cancellationToken = default)
    {
        var normalizedCode = studentCode.Trim().ToUpperInvariant();
        var row = await context.StudentAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Role == (int)UserRole.Student
                && account.StudentCode.ToUpper() == normalizedCode, cancellationToken);
        return row is null ? null : MapUser(row);
    }

    public async Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedEmail)) return null;
        var row = await context.StudentAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Role == (int)UserRole.Student
                && account.Email != null
                && account.Email.ToLower() == normalizedEmail, cancellationToken);
        return row is null ? null : MapUser(row);
    }

    public async Task<User?> FindByIdAsync(int userId, CancellationToken cancellationToken = default)
    {
        var row = await context.StudentAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == userId && account.Role == (int)UserRole.Student, cancellationToken);
        return row is null ? null : MapUser(row);
    }

    public async Task<RoomAssignment?> GetActiveAssignmentAsync(string studentCode, CancellationToken cancellationToken = default)
    {
        var normalizedCode = studentCode.Trim().ToUpperInvariant();
        var row = await (from assignment in context.RoomAssignments.AsNoTracking()
            join room in context.Rooms.AsNoTracking() on assignment.RoomId equals room.Id
            join building in context.Buildings.AsNoTracking() on room.BuildingId equals building.Id
            where assignment.Status == (int)RoomAssignmentStatus.Active
                && assignment.StudentCode.ToUpper() == normalizedCode
            select new { Assignment = assignment, Room = room, Building = building })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null) return null;

        var buildingEntity = new Building
        {
            Id = row.Building.Id,
            Code = row.Building.Code,
            Name = row.Building.Name,
            Area = (BuildingArea)row.Building.Area,
            DesignatedGender = (Gender)row.Building.DesignatedGender,
            TotalRooms = row.Building.TotalRooms,
            Capacity = row.Building.Capacity
        };
        var roomEntity = new Room
        {
            Id = row.Room.Id,
            BuildingId = row.Room.BuildingId,
            Building = buildingEntity,
            RoomNumber = row.Room.RoomNumber,
            Floor = row.Room.Floor,
            Capacity = row.Room.Capacity,
            CurrentOccupancy = row.Room.CurrentOccupancy,
            ConfiguredStatus = row.Room.Status.HasValue ? (RoomStatus)row.Room.Status.Value : null
        };
        buildingEntity.Rooms.Add(roomEntity);

        return new RoomAssignment
        {
            Id = ParseAssignmentId(row.Assignment.Id),
            StudentMssv = row.Assignment.StudentCode,
            RoomId = row.Room.Id,
            Room = roomEntity,
            StartDate = ParseDate(row.Assignment.StartDate) ?? DateOnly.FromDateTime(DateTime.UtcNow),
            EndDate = ParseDate(row.Assignment.EndDate),
            Status = (RoomAssignmentStatus)row.Assignment.Status
        };
    }

    public async Task<bool> UpdateSecurityAsync(
        int userId,
        string expectedSecurityStamp,
        string passwordHash,
        bool mustChangePassword,
        string newSecurityStamp,
        CancellationToken cancellationToken = default)
    {
        var updated = await context.StudentAccounts
            .Where(account => account.Id == userId
                && account.Role == (int)UserRole.Student
                && account.Status == (int)UserStatus.Active
                && account.SecurityStamp == expectedSecurityStamp)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(account => account.PasswordHash, passwordHash)
                .SetProperty(account => account.MustChangePassword, mustChangePassword)
                .SetProperty(account => account.SecurityStamp, newSecurityStamp), cancellationToken);
        return updated == 1;
    }

    private static User MapUser(StudentAccountRow row) => new()
    {
        Id = row.Id,
        StudentCode = row.StudentCode,
        FullName = row.FullName,
        Email = row.Email,
        PasswordHash = row.PasswordHash,
        Role = (UserRole)row.Role,
        Status = (UserStatus)row.Status,
        MustChangePassword = row.MustChangePassword,
        SecurityStamp = row.SecurityStamp,
        Gender = row.Gender.HasValue ? (Gender)row.Gender.Value : null,
        DateOfBirth = ParseDate(row.DateOfBirth),
        Phone = row.Phone,
        Cccd = row.Cccd,
        Hometown = row.Hometown,
        Ethnicity = row.Ethnicity,
        ParentName = row.ParentName,
        ParentPhone = row.ParentPhone,
        Nationality = row.Nationality,
        RoomId = row.RoomId,
        CreatedAt = ParseTimestamp(row.CreatedAt)
    };

    private static DateOnly? ParseDate(string? value) => DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        ? date
        : null;

    private static DateTime ParseTimestamp(string? value) => DateTime.TryParse(
        value,
        CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
        out var timestamp)
        ? timestamp
        : DateTime.UtcNow;

    private static Guid ParseAssignmentId(string idValue)
    {
        if (Guid.TryParse(idValue, out var guid))
        {
            return guid;
        }

        if (int.TryParse(idValue, out var intId))
        {
            var bytes = new byte[16];
            BitConverter.GetBytes(intId).CopyTo(bytes, 0);
            return new Guid(bytes);
        }

        return Guid.NewGuid();
    }
}

public sealed class DisabledStudentAccountStore : IStudentAccountStore
{
    public bool IsEnabled => false;
    public Task<User?> FindByCodeAsync(string studentCode, CancellationToken cancellationToken = default) => Task.FromResult<User?>(null);
    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult<User?>(null);
    public Task<User?> FindByIdAsync(int userId, CancellationToken cancellationToken = default) => Task.FromResult<User?>(null);
    public Task<RoomAssignment?> GetActiveAssignmentAsync(string studentCode, CancellationToken cancellationToken = default) => Task.FromResult<RoomAssignment?>(null);
    public Task<bool> UpdateSecurityAsync(int userId, string expectedSecurityStamp, string passwordHash, bool mustChangePassword, string newSecurityStamp, CancellationToken cancellationToken = default) => Task.FromResult(false);
}
