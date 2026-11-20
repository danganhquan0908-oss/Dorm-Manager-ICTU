using DormFix.Application.DTOs.Residents;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using DormFix.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DormFix.IntegrationTests.Residents;

public sealed class ResidentImportServiceTests
{
    [Fact]
    public async Task Commit_import_creates_account_assignment_and_emails_one_time_password()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var emailSender = new RecordingCredentialEmailSender();
        var service = CreateService(context, [ValidRow()], emailSender);

        var result = await service.CommitAsync(Stream.Null, importedBy: 2);

        result.CreatedRows.Should().Be(1);
        result.CredentialEmailsSent.Should().Be(1);
        result.FailedCredentialEmails.Should().BeEmpty();
        var student = await context.Users.SingleAsync(user => user.StudentCode == "20260002");
        student.MustChangePassword.Should().BeTrue();
        student.PasswordHash.Should().NotBe(emailSender.LastTemporaryPassword);
        new PasswordHasher().VerifyPassword(emailSender.LastTemporaryPassword!, student.PasswordHash).Should().BeTrue();
        var assignment = await context.RoomAssignments.Include(item => item.Room).ThenInclude(room => room!.Building)
            .SingleAsync(item => item.StudentMssv == student.StudentCode);
        assignment.Status.Should().Be(RoomAssignmentStatus.Active);
        assignment.Room!.Building!.Code.Should().Be("A2");
    }

    [Fact]
    public async Task Preview_rejects_duplicate_mssv_and_gender_mismatch_without_commit_eligibility()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var repeated = ValidRow();
        var duplicateOne = CopyRow(repeated, rowNumber: 2, buildingCode: "A1", gender: "Nữ");
        var duplicateTwo = CopyRow(repeated, rowNumber: 3, buildingCode: "A2", gender: "Nữ");
        var service = CreateService(context, [duplicateOne, duplicateTwo], new RecordingCredentialEmailSender());

        var preview = await service.PreviewAsync(Stream.Null);

        preview.CanCommit.Should().BeFalse();
        preview.Errors.Select(issue => issue.ErrorCode).Should().Contain("DUPLICATE_MSSV_IN_FILE");
        preview.Errors.Select(issue => issue.ErrorCode).Should().Contain("GENDER_BUILDING_MISMATCH");
        (await context.Users.CountAsync(user => user.StudentCode == "20260002")).Should().Be(0);
    }

    [Fact]
    public async Task Preview_rejects_room_capacity_over_four()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        for (var index = 0; index < 3; index++)
        {
            var code = $"EXTRA{index}";
            context.Users.Add(new User
            {
                StudentCode = code,
                FullName = $"Cư dân {index}",
                PasswordHash = "test-only-hash",
                Role = UserRole.Student,
                Status = UserStatus.Active,
                Gender = Gender.Male,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                RoomId = factory.StudentRoomId
            });
            context.RoomAssignments.Add(new RoomAssignment
            {
                StudentMssv = code,
                RoomId = factory.StudentRoomId,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = RoomAssignmentStatus.Active
            });
        }
        await context.SaveChangesAsync();
        var fullRoomRow = CopyRow(ValidRow(), studentCode: "20260003", buildingCode: "A1", gender: "Nam");
        var service = CreateService(context, [fullRoomRow], new RecordingCredentialEmailSender());

        var preview = await service.PreviewAsync(Stream.Null);

        preview.Errors.Select(issue => issue.ErrorCode).Should().Contain("ROOM_CAPACITY_EXCEEDED");
        preview.CanCommit.Should().BeFalse();
    }

    [Fact]
    public async Task Transfer_then_checkout_preserves_history_and_revokes_the_student_session()
    {
        using var factory = new DormFixApiFactory();
        await factory.InitializeDatabaseAsync();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DormFixDbContext>();
        var targetRoomId = await context.Rooms.Where(room => room.Building!.Code == "A3")
            .Select(room => room.Id).SingleAsync();
        var oldStamp = (await context.Users.SingleAsync(user => user.StudentCode == DormFixApiFactory.StudentCode)).SecurityStamp;
        var service = CreateService(context, [], new RecordingCredentialEmailSender());

        await service.TransferAsync(DormFixApiFactory.StudentCode, targetRoomId, "Theo quyết định điều phối");
        var assignmentsAfterTransfer = await context.RoomAssignments
            .Where(item => item.StudentMssv == DormFixApiFactory.StudentCode).OrderBy(item => item.StartDate).ToListAsync();
        assignmentsAfterTransfer.Count.Should().Be(2);
        assignmentsAfterTransfer.Count(item => item.Status == RoomAssignmentStatus.Active).Should().Be(1);
        assignmentsAfterTransfer.Single(item => item.Status == RoomAssignmentStatus.Active).RoomId.Should().Be(targetRoomId);

        await service.CheckoutAsync(DormFixApiFactory.StudentCode, DateOnly.FromDateTime(DateTime.UtcNow), "Đã nhận phòng sạch", actorId: 2);

        var student = await context.Users.SingleAsync(user => user.StudentCode == DormFixApiFactory.StudentCode);
        student.Status.Should().Be(UserStatus.CheckedOut);
        student.SecurityStamp.Should().NotBe(oldStamp);
        (await context.RoomAssignments.CountAsync(item => item.StudentMssv == DormFixApiFactory.StudentCode
            && item.Status == RoomAssignmentStatus.Active)).Should().Be(0);
    }

    private static ResidentImportService CreateService(
        IDormFixDbContext context,
        IReadOnlyList<ResidentImportRow> rows,
        RecordingCredentialEmailSender emailSender) => new(
            context,
            new FixedWorkbookReader(rows),
            new ResidentCredentialService(new PasswordHasher()),
            emailSender,
            credentialIssuanceApproved: true);

    private static ResidentImportRow ValidRow() => new()
    {
        RowNumber = 2,
        StudentCode = "20260002",
        FullName = "Trần Bình",
        Gender = "Nữ",
        DateOfBirth = "2004-05-17",
        Phone = "+84912345679",
        Email = "binh@example.test",
        Nationality = "Việt Nam",
        BuildingCode = "A2",
        RoomNumber = "101",
        StartDate = "2026-08-20"
    };

    private static ResidentImportRow CopyRow(
        ResidentImportRow row,
        int? rowNumber = null,
        string? studentCode = null,
        string? buildingCode = null,
        string? gender = null) => new()
    {
        RowNumber = rowNumber ?? row.RowNumber,
        StudentCode = studentCode ?? row.StudentCode,
        FullName = row.FullName,
        Gender = gender ?? row.Gender,
        DateOfBirth = row.DateOfBirth,
        Phone = row.Phone,
        Email = row.Email,
        Nationality = row.Nationality,
        BuildingCode = buildingCode ?? row.BuildingCode,
        RoomNumber = row.RoomNumber,
        StartDate = row.StartDate,
        EndDate = row.EndDate
    };

    private sealed class FixedWorkbookReader(IReadOnlyList<ResidentImportRow> rows) : IResidentWorkbookReader
    {
        public Task<IReadOnlyList<ResidentImportRow>> ReadAsync(Stream workbook, CancellationToken cancellationToken = default)
            => Task.FromResult(rows);
    }

    private sealed class RecordingCredentialEmailSender : IResidentCredentialEmailSender
    {
        public bool IsConfigured => true;
        public string? LastTemporaryPassword { get; private set; }

        public Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default)
        {
            LastTemporaryPassword = temporaryPassword;
            return Task.CompletedTask;
        }
    }
}
