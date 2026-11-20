using System.Data;
using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Services;

/// <summary>Projects the authenticated student and current residence assignment from the student source into SQL Server.</summary>
public sealed class StudentAccountSynchronizer(
    DormFixDbContext context,
    IStudentAccountStore studentAccounts)
{
    public async Task<User> SynchronizeAsync(string studentCode, CancellationToken cancellationToken = default)
    {
        var normalizedCode = studentCode.Trim();
        if (string.IsNullOrWhiteSpace(normalizedCode))
            throw new InvalidOperationException("Phiên đăng nhập không có mã sinh viên hợp lệ.");

        if (!studentAccounts.IsEnabled)
        {
            var user = await context.Users
                .FirstOrDefaultAsync(u => u.StudentCode == normalizedCode && u.Role == UserRole.Student, cancellationToken);
            if (user is null || user.Status != UserStatus.Active)
                throw new KeyNotFoundException("Không tìm thấy tài khoản sinh viên đang hoạt động trong nguồn dữ liệu.");
            return user;
        }

        var sourceStudent = await studentAccounts.FindByCodeAsync(normalizedCode, cancellationToken);

        if (sourceStudent is null || sourceStudent.Role != UserRole.Student || sourceStudent.Status != UserStatus.Active)
            throw new KeyNotFoundException("Không tìm thấy tài khoản sinh viên đang hoạt động trong nguồn dữ liệu.");

        var sourceAssignment = studentAccounts.IsEnabled
            ? await studentAccounts.GetActiveAssignmentAsync(sourceStudent.StudentCode, cancellationToken)
            : null;

        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var sqlStudent = await context.Users.FirstOrDefaultAsync(
            user => user.StudentCode == sourceStudent.StudentCode, cancellationToken);
        if (sqlStudent is not null && sqlStudent.Role != UserRole.Student)
            throw new InvalidOperationException("Mã sinh viên đang được sử dụng bởi tài khoản cán bộ trong SQL Server.");

        if (sqlStudent is null)
        {
            sqlStudent = new User { StudentCode = sourceStudent.StudentCode };
            context.Users.Add(sqlStudent);
        }

        CopyStudentProfile(sourceStudent, sqlStudent);

        var activeAssignment = await context.RoomAssignments.FirstOrDefaultAsync(
            assignment => assignment.StudentMssv == sourceStudent.StudentCode
                && assignment.Status == RoomAssignmentStatus.Active,
            cancellationToken);

        if (sourceAssignment is null)
        {
            if (activeAssignment is not null)
            {
                activeAssignment.Status = RoomAssignmentStatus.CheckedOut;
                activeAssignment.EndDate ??= DateOnly.FromDateTime(DateTime.UtcNow);
            }
            sqlStudent.RoomId = null;
        }
        else
        {
            var buildingCode = sourceAssignment.Room?.Building?.Code;
            var roomNumber = sourceAssignment.Room?.RoomNumber;
            if (string.IsNullOrWhiteSpace(buildingCode) || string.IsNullOrWhiteSpace(roomNumber))
                throw new InvalidOperationException("Không đọc được tòa và phòng hiện tại của sinh viên từ cơ sở dữ liệu nguồn.");

            var sqlRoom = await context.Rooms
                .Include(room => room.Building)
                .FirstOrDefaultAsync(room => room.RoomNumber == roomNumber
                    && room.Building != null
                    && room.Building.Code == buildingCode, cancellationToken);
            if (sqlRoom is null)
                throw new InvalidOperationException($"Phòng {buildingCode}-{roomNumber} chưa có trong SQL Server nên chưa thể gửi phiếu.");

            sqlStudent.RoomId = sqlRoom.Id;
            if (activeAssignment is null)
            {
                context.RoomAssignments.Add(new RoomAssignment
                {
                    StudentMssv = sqlStudent.StudentCode,
                    Student = sqlStudent,
                    RoomId = sqlRoom.Id,
                    Room = sqlRoom,
                    StartDate = sourceAssignment.StartDate,
                    EndDate = sourceAssignment.EndDate,
                    Status = RoomAssignmentStatus.Active
                });
            }
            else if (activeAssignment.RoomId != sqlRoom.Id)
            {
                activeAssignment.Status = RoomAssignmentStatus.Transferred;
                activeAssignment.EndDate ??= sourceAssignment.StartDate > DateOnly.MinValue
                    ? sourceAssignment.StartDate.AddDays(-1)
                    : DateOnly.FromDateTime(DateTime.UtcNow);
                context.RoomAssignments.Add(new RoomAssignment
                {
                    StudentMssv = sqlStudent.StudentCode,
                    Student = sqlStudent,
                    RoomId = sqlRoom.Id,
                    Room = sqlRoom,
                    StartDate = sourceAssignment.StartDate,
                    EndDate = sourceAssignment.EndDate,
                    Status = RoomAssignmentStatus.Active
                });
            }
            else
            {
                activeAssignment.StartDate = sourceAssignment.StartDate;
                activeAssignment.EndDate = sourceAssignment.EndDate;
                activeAssignment.Status = RoomAssignmentStatus.Active;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return sqlStudent;
    }

    private static void CopyStudentProfile(User source, User target)
    {
        target.FullName = source.FullName;
        target.Email = NullIfWhiteSpace(source.Email);
        target.PasswordHash = source.PasswordHash;
        target.Role = UserRole.Student;
        target.Status = source.Status;
        target.MustChangePassword = source.MustChangePassword;
        target.SecurityStamp = source.SecurityStamp;
        target.Gender = source.Gender;
        target.DateOfBirth = source.DateOfBirth;
        target.Phone = NullIfWhiteSpace(source.Phone);
        target.Nationality = NullIfWhiteSpace(source.Nationality);
        target.Cccd = NullIfWhiteSpace(source.Cccd);
        target.Hometown = NullIfWhiteSpace(source.Hometown);
        target.Ethnicity = NullIfWhiteSpace(source.Ethnicity);
        target.ParentName = NullIfWhiteSpace(source.ParentName);
        target.ParentPhone = NullIfWhiteSpace(source.ParentPhone);
        target.CreatedAt = source.CreatedAt;
    }

    private static string? NullIfWhiteSpace(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
