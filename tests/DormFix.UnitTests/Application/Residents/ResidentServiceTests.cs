using DormFix.Application.DTOs.Residents;
using DormFix.Application.Exceptions;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Application.Validators;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Domain.Exceptions;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using DormFix.UnitTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DormFix.UnitTests.Application.Residents;

public sealed class ResidentServiceTests
{
    [Fact]
    public async Task Commit_creates_a_hashed_initial_credential_and_one_active_room_assignment()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var email = new RecordingEmailSender();
        var service = CreateService(database.Context, [ValidRow()], email);

        var result = await service.CommitAsync(Stream.Null, importedBy: database.WardenId);

        result.CreatedRows.Should().Be(1);
        result.CredentialEmailsSent.Should().Be(1);
        email.LastTemporaryPassword.Should().NotBeNullOrWhiteSpace();
        var student = await database.Context.Users.SingleAsync(user => user.StudentCode == "20260002");
        student.MustChangePassword.Should().BeTrue();
        new PasswordHasher().VerifyPassword(email.LastTemporaryPassword!, student.PasswordHash).Should().BeTrue();
        (await database.Context.RoomAssignments.CountAsync(item => item.StudentMssv == student.StudentCode
            && item.Status == RoomAssignmentStatus.Active)).Should().Be(1);
    }

    [Fact]
    public async Task Preview_and_commit_succeed_directly_into_db_without_security_owner_approval_or_smtp()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var service = new ResidentImportService(
            database.Context,
            new FixedWorkbookReader([ValidRow()]),
            new ResidentCredentialService(new PasswordHasher()),
            new UnconfiguredEmailSender(),
            credentialIssuanceApproved: false);

        var preview = await service.PreviewAsync(Stream.Null);
        preview.CanCommit.Should().BeTrue();
        preview.BlockingReason.Should().BeNull();

        var result = await service.CommitAsync(Stream.Null, importedBy: database.WardenId);
        result.CreatedRows.Should().Be(1);
        result.CredentialEmailsSent.Should().Be(0);

        var student = await database.Context.Users.SingleAsync(user => user.StudentCode == "20260002");
        student.PasswordHash.Should().NotBeNullOrWhiteSpace();
        student.MustChangePassword.Should().BeTrue();
    }

    [Fact]
    public async Task Commit_rejects_a_mixed_invalid_batch_without_partial_resident_writes()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var rows = new[] { ValidRow(), Copy(ValidRow(), "20260003", "Nam", "A99") };
        var service = CreateService(database.Context, rows, new RecordingEmailSender());

        var act = () => service.CommitAsync(Stream.Null, importedBy: database.WardenId);

        await act.Should().ThrowAsync<ResidentImportValidationException>();
        (await database.Context.Users.CountAsync(user => user.Role == UserRole.Student)).Should().Be(0);
        (await database.Context.RoomAssignments.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Preview_rejects_duplicate_student_codes()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var duplicateRows = new[]
        {
            Copy(ValidRow(), "20260004", "Nữ", "A2", rowNumber: 2),
            Copy(ValidRow(), "20260004", "Nữ", "A2", rowNumber: 3)
        };
        var preview = await CreateService(database.Context, duplicateRows, new RecordingEmailSender()).PreviewAsync(Stream.Null);

        preview.Errors.Select(error => error.ErrorCode).Should().Contain("DUPLICATE_MSSV_IN_FILE");
        preview.CanCommit.Should().BeFalse();
    }

    [Fact]
    public async Task Preview_allows_any_gender_in_any_building_and_rejects_room_capacity_exceeded()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var crossBuildingPreview = await CreateService(database.Context,
            [Copy(ValidRow(), "20260005", "Nam", "A2")], new RecordingEmailSender()).PreviewAsync(Stream.Null);
        crossBuildingPreview.Errors.Should().BeEmpty();
        crossBuildingPreview.CanCommit.Should().BeTrue();

        for (var index = 0; index < 4; index++) await database.AddStudentAsync($"OCCUPANT{index}");
        var fullRoom = await CreateService(database.Context,
            [Copy(ValidRow(), "20260006", "Nam", "A1")], new RecordingEmailSender()).PreviewAsync(Stream.Null);
        fullRoom.Errors.Select(error => error.ErrorCode).Should().Contain("ROOM_CAPACITY_EXCEEDED");
    }

    [Fact]
    public async Task Transfer_allows_moving_resident_between_any_buildings_regardless_of_gender()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        await database.AddStudentAsync("20260011", buildingCode: "A1", roomNumber: "101", gender: Gender.Male);
        var targetRoomId = await database.Context.Rooms.Where(room => room.Building!.Code == "A2" && room.RoomNumber == "101")
            .Select(room => room.Id).SingleAsync();
        var service = CreateService(database.Context, [], new RecordingEmailSender());

        await service.TransferAsync("20260011", targetRoomId, "Điều chuyển sang A2");

        var active = await database.Context.RoomAssignments.SingleAsync(item => item.StudentMssv == "20260011" && item.Status == RoomAssignmentStatus.Active);
        active.RoomId.Should().Be(targetRoomId);
    }

    [Fact]
    public async Task Transfer_preserves_history_and_keeps_one_active_assignment()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        await database.AddStudentAsync("20260007");
        var targetRoomId = await database.Context.Rooms.Where(room => room.Building!.Code == "A1" && room.RoomNumber == "102")
            .Select(room => room.Id).SingleAsync();
        var service = CreateService(database.Context, [], new RecordingEmailSender());

        await service.TransferAsync("20260007", targetRoomId, "Đổi phòng");

        var assignments = await database.Context.RoomAssignments.Where(item => item.StudentMssv == "20260007").ToListAsync();
        assignments.Should().HaveCount(2);
        assignments.Count(item => item.Status == RoomAssignmentStatus.Active).Should().Be(1);
        assignments.Single(item => item.Status == RoomAssignmentStatus.Active).RoomId.Should().Be(targetRoomId);
    }

    [Fact]
    public async Task Transfer_rejects_full_room_without_ending_current_assignment()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        await database.AddStudentAsync("20260008");
        await database.AddStudentAsync("20260009", roomNumber: "102");
        var targetRoomId = await database.Context.Rooms.Where(room => room.Building!.Code == "A1" && room.RoomNumber == "102")
            .Select(room => room.Id).SingleAsync();
        var service = CreateService(database.Context, [], new RecordingEmailSender());

        var act = () => service.TransferAsync("20260008", targetRoomId, null);

        await act.Should().ThrowAsync<RoomCapacityExceededException>();
        (await database.Context.RoomAssignments.CountAsync(item => item.StudentMssv == "20260008"
            && item.Status == RoomAssignmentStatus.Active)).Should().Be(1);
    }

    [Fact]
    public async Task Checkout_ends_assignment_saves_inspection_and_revokes_access()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20260010");
        var oldStamp = student.SecurityStamp;
        var vehicle = new Vehicle
        {
            StudentMssv = student.StudentCode,
            LicensePlate = "59A-12345",
            VehicleType = "Motorcycle",
            Status = 1
        };
        database.Context.Vehicles.Add(vehicle);
        database.Context.ParkingContracts.Add(new ParkingContract
        {
            Vehicle = vehicle,
            StudentMssv = student.StudentCode,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(-1)),
            EndDate = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(1)),
            MonthlyFee = 100_000,
            SePayCode = "MPS20260010",
            Status = "Active"
        });
        await database.Context.SaveChangesAsync();
        var service = CreateService(database.Context, [], new RecordingEmailSender());

        await service.CheckoutAsync(student.StudentCode, DateOnly.FromDateTime(DateTime.UtcNow), "Đã kiểm tra phòng", actorId: database.WardenId);

        student.Status.Should().Be(UserStatus.CheckedOut);
        student.SecurityStamp.Should().NotBe(oldStamp);
        var assignment = await database.Context.RoomAssignments.SingleAsync(item => item.StudentMssv == student.StudentCode);
        assignment.Status.Should().Be(RoomAssignmentStatus.CheckedOut);
        assignment.CheckoutInspectionNote.Should().Be("Đã kiểm tra phòng");
        (await database.Context.ParkingContracts.SingleAsync()).Status.Should().Be("CheckoutPendingRefund");
    }

    [Fact]
    public async Task GetBuildings_returns_all_eleven_buildings_with_topology()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var service = CreateService(database.Context, [], new RecordingEmailSender());

        var buildings = await service.GetBuildingsAsync();

        buildings.Should().HaveCount(11);
        buildings.Select(b => b.Code).Should().Contain(["A1", "A2", "A3", "A11"]);
        var a1 = buildings.Single(b => b.Code == "A1");
        a1.HasFullAmenities.Should().BeTrue();
        a1.DefaultAmenities.Should().Contain("ĐHNL");
    }

    [Fact]
    public async Task SearchResidents_finds_by_student_name_and_room_number()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20260015", buildingCode: "A1", roomNumber: "101");
        student.FullName = "Nguyễn Văn An";
        student.Cccd = "079204001234";
        await database.Context.SaveChangesAsync();

        var service = CreateService(database.Context, [], new RecordingEmailSender());

        var byName = await service.SearchResidentsAsync("Văn An");
        byName.Should().ContainSingle(r => r.StudentCode == "20260015" && r.RoomNumber == "101" && r.BuildingCode == "A1");

        var byRoom = await service.SearchResidentsAsync("101");
        byRoom.Should().Contain(r => r.StudentCode == "20260015");

        var byCccd = await service.SearchResidentsAsync("079204");
        byCccd.Should().ContainSingle(r => r.StudentCode == "20260015");

        var byComposite = await service.SearchResidentsAsync("A1-101");
        byComposite.Should().Contain(r => r.StudentCode == "20260015");
    }

    [Fact]
    public void GenerateSampleWorkbook_creates_valid_xlsx_bytes()
    {
        var bytes = ResidentImportService.GenerateSampleWorkbook();
        bytes.Should().NotBeNullOrEmpty();
        bytes.Length.Should().BeGreaterThan(100);
    }

    [Fact]
    public async Task GetRoomMap_includes_rich_student_profile_details()
    {
        await using var database = await UnitTestDatabase.CreateAsync();
        var student = await database.AddStudentAsync("20260016", buildingCode: "A1", roomNumber: "101");
        student.Hometown = "Đà Nẵng";
        student.Cccd = "048204005678";
        student.ParentName = "Nguyễn Phụ Huynh";
        student.ParentPhone = "+84905123456";
        await database.Context.SaveChangesAsync();

        var service = CreateService(database.Context, [], new RecordingEmailSender());
        var rooms = await service.GetRoomMapAsync("A1", floor: 1);

        var room = rooms.Single(r => r.RoomNumber == "101");
        room.Residents.Should().ContainSingle(r => r.StudentCode == "20260016");
        var resident = room.Residents.Single(r => r.StudentCode == "20260016");
        resident.Hometown.Should().Be("Đà Nẵng");
        resident.Cccd.Should().Be("048204005678");
        resident.ParentName.Should().Be("Nguyễn Phụ Huynh");
        resident.ParentPhone.Should().Be("+84905123456");
    }

    private static ResidentImportService CreateService(
        DormFixDbContext context,
        IReadOnlyList<ResidentImportRow> rows,
        RecordingEmailSender emailSender) => new(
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
        Gender = "Nam",
        DateOfBirth = "2004-05-17",
        Phone = "+84912345679",
        Email = "binh@example.test",
        Nationality = "Việt Nam",
        BuildingCode = "A1",
        RoomNumber = "101",
        StartDate = "2026-08-20"
    };

    private static ResidentImportRow Copy(ResidentImportRow row, string studentCode, string gender, string buildingCode, int? rowNumber = null) => new()
    {
        RowNumber = rowNumber ?? row.RowNumber,
        StudentCode = studentCode,
        FullName = row.FullName,
        Gender = gender,
        DateOfBirth = row.DateOfBirth,
        Phone = row.Phone,
        Email = row.Email,
        Nationality = row.Nationality,
        BuildingCode = buildingCode,
        RoomNumber = row.RoomNumber,
        StartDate = row.StartDate,
        EndDate = row.EndDate
    };

    private sealed class FixedWorkbookReader(IReadOnlyList<ResidentImportRow> rows) : IResidentWorkbookReader
    {
        public Task<IReadOnlyList<ResidentImportRow>> ReadAsync(Stream workbook, CancellationToken cancellationToken = default)
            => Task.FromResult(rows);
    }

    private sealed class RecordingEmailSender : IResidentCredentialEmailSender
    {
        public bool IsConfigured => true;
        public string? LastTemporaryPassword { get; private set; }

        public Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default)
        {
            LastTemporaryPassword = temporaryPassword;
            return Task.CompletedTask;
        }
    }

    private sealed class UnconfiguredEmailSender : IResidentCredentialEmailSender
    {
        public bool IsConfigured => false;

        public Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("SMTP is not configured.");
    }
}
