using System.IO.Compression;
using System.Security;
using System.Text;
using DormFix.Application.DTOs.Residents;
using DormFix.Application.Interfaces;
using DormFix.Application.Services;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DormFix.UnitTests.Infrastructure;

public sealed class ExcelServiceTests
{
    [Theory]
    [InlineData("TH TO A3\nĐHNL\n6/6", "TH TO")]
    [InlineData("A3 TH TO", "TH TO")]
    [InlineData("A3 TH TO\n6/6", "TH TO")]
    [InlineData("TH BE \nĐHNL\n3/3", "TH BE")]
    [InlineData("TH BÉ A4 3/3", "TH BE")]
    [InlineData("TH BÉ A6\n4/4", "TH BE")]
    [InlineData("TH1 A4\n6/6", "TH1A4")]
    [InlineData("TH2 A4 6/6", "TH2A4")]
    [InlineData("TH A5\n5/5 ĐHNL", "THA5")]
    [InlineData("TH1 A6\n5/5", "TH1A6")]
    [InlineData("TH2\n6/6\n A6", "TH2")]
    [InlineData("TH    5/5", "TH")]
    [InlineData("P1\n7/7\n", "P1")]
    [InlineData("P 160 \n3/3", "P160")]
    public void NormalizeRosterRoom_preserves_distinct_basement_and_numbered_rooms(string rawLabel, string expected)
    {
        ExcelService.NormalizeRosterRoom(rawLabel).Should().Be(expected);
    }

    [Fact]
    public async Task PreviewAsync_resolves_all_rooms_from_real_roster_workbook_without_unknown_room_errors()
    {
        var repoRoot = FindRepoRoot();
        var workbookPath = Path.Combine(repoRoot, "DS TẠM TRÚ.xlsx");
        if (!File.Exists(workbookPath)) return;

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();

        var service = new ResidentImportService(
            context,
            new ExcelService(),
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        await using var stream = new FileStream(workbookPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var preview = await service.PreviewAsync(stream);

        preview.Errors.Where(e => e.ErrorCode == "UNKNOWN_ROOM").Should().BeEmpty();
        preview.Errors.Where(e => e.ErrorCode == "UNKNOWN_BUILDING").Should().BeEmpty();
        // Vacant room-header placeholder row (482) and numeric totals footer row (1093) must be skipped cleanly.
        preview.Errors.Select(e => e.RowNumber).Should().NotContain([482, 1093]);
        // Rows with missing/invalid MSSV in a workbook without an Email column must not emit cascade INVALID_EMAIL.
        preview.Errors.Where(e => e.ErrorCode == "INVALID_EMAIL").Should().BeEmpty();
        // Unfinished "DTC" prefix must be reported as INVALID_MSSV instead of DUPLICATE_MSSV_IN_FILE.
        preview.Errors.Should().Contain(e => e.RowNumber == 763 && e.ErrorCode == "INVALID_MSSV");
        preview.Errors.Should().Contain(e => e.RowNumber == 1082 && e.ErrorCode == "INVALID_MSSV");
        preview.Errors.Should().NotContain(e => (e.RowNumber == 763 || e.RowNumber == 1082) && e.ErrorCode == "DUPLICATE_MSSV_IN_FILE");
        // A5-THA5 (6/6) and A5-P63 (ĐH/6) match their declared Excel capacities (no ROOM_CAPACITY_EXCEEDED on rows 422 or 436-441).
        preview.Errors.Should().NotContain(e => e.RowNumber == 422 && e.ErrorCode == "ROOM_CAPACITY_EXCEEDED");
        preview.Errors.Should().NotContain(e => e.RowNumber >= 436 && e.RowNumber <= 441 && e.ErrorCode == "ROOM_CAPACITY_EXCEEDED");
        // Students below row 482 must still inherit room A5-P70 (NL).
        await using var rawStream = new FileStream(workbookPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var rawRows = await new ExcelService().ReadAsync(rawStream);
        rawRows.Single(r => r.RowNumber == 483).Should().Match<ResidentImportRow>(r =>
            r.BuildingCode == "A5" && r.RoomNumber == "P70" && r.HasWaterHeater == true);
        rawRows.Single(r => r.RowNumber == 422).RoomCapacity.Should().Be(6);
        rawRows.Single(r => r.RowNumber == 436).RoomCapacity.Should().Be(6);
    }

    [Theory]
    [InlineData("TH A5\n6/6 ĐHNL", 6)]
    [InlineData("P63\nĐH/6", 6)]
    [InlineData("P210\nĐH\n8/8", 8)]
    [InlineData("P91\n", null)]
    public void ParseRoomCapacity_extracts_declared_capacity_from_roster_cell(string rawLabel, int? expectedCapacity)
    {
        ExcelService.ParseRoomCapacity(rawLabel).Should().Be(expectedCapacity);
    }

    [Fact]
    public async Task PreviewAsync_does_not_report_false_capacity_exceeded_for_invalid_mssv_in_already_full_room()
    {
        var repoRoot = FindRepoRoot();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();

        var p207 = await context.Rooms.SingleAsync(r => r.Building!.Code == "A11" && r.RoomNumber == "P207");
        for (var i = 1; i <= p207.Capacity; i++)
        {
            var code = $"DTC2550000{i}";
            context.Users.Add(new DormFix.Domain.Entities.User
            {
                StudentCode = code,
                FullName = $"Cư dân {i}",
                PasswordHash = "hash",
                Role = DormFix.Domain.Enums.UserRole.Student,
                Status = DormFix.Domain.Enums.UserStatus.Active,
                Gender = DormFix.Domain.Enums.Gender.Male,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                RoomId = p207.Id
            });
            context.RoomAssignments.Add(new DormFix.Domain.Entities.RoomAssignment
            {
                StudentMssv = code,
                RoomId = p207.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = DormFix.Domain.Enums.RoomAssignmentStatus.Active
            });
        }
        await context.SaveChangesAsync();

        var rows = new[]
        {
            MakeRow(1034, "", "A11", "P207"),
            MakeRow(1035, "DTC25500002", "A11", "P207"),
            MakeRow(1036, "DTC25500003", "A11", "P207"),
            MakeRow(1037, "DTC25500004", "A11", "P207")
        };
        var service = new ResidentImportService(
            context,
            new FixedWorkbookReader(rows),
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        var preview = await service.PreviewAsync(Stream.Null);

        preview.Errors.Should().Contain(e => e.RowNumber == 1034 && e.ErrorCode == "INVALID_MSSV");
        preview.Errors.Should().NotContain(e => e.RowNumber == 1034 && e.ErrorCode == "ROOM_CAPACITY_EXCEEDED");
    }

    [Fact]
    public async Task Preview_and_commit_reconcile_corrected_mssv_for_existing_same_room_resident_without_false_capacity_error()
    {
        var repoRoot = FindRepoRoot();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();
        var warden = new DormFix.Domain.Entities.User
        {
            StudentCode = "WARDEN-FIX",
            FullName = "Quản sinh",
            PasswordHash = "hash",
            Role = DormFix.Domain.Enums.UserRole.Warden,
            Status = DormFix.Domain.Enums.UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        context.Users.Add(warden);

        var a8p150 = await context.Rooms.SingleAsync(r => r.Building!.Code == "A8" && r.RoomNumber == "P150");
        var existingResidents = new[]
        {
            ("TEST260001", "Sinh viên Test 1"),
            ("TEST260002", "Sinh viên Test 2"),
            ("TEST260003", "Sinh viên Test 3"),
            ("TEST263300-16", "Sinh viên Test 4")
        };
        foreach (var (code, name) in existingResidents)
        {
            context.Users.Add(new DormFix.Domain.Entities.User
            {
                StudentCode = code,
                FullName = name,
                PasswordHash = "hash",
                Role = DormFix.Domain.Enums.UserRole.Student,
                Status = DormFix.Domain.Enums.UserStatus.Active,
                Gender = DormFix.Domain.Enums.Gender.Female,
                Cccd = code == "TEST263300-16" ? "000000000123" : null,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                RoomId = a8p150.Id
            });
            context.RoomAssignments.Add(new DormFix.Domain.Entities.RoomAssignment
            {
                StudentMssv = code,
                RoomId = a8p150.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = DormFix.Domain.Enums.RoomAssignmentStatus.Active
            });
        }
        await context.SaveChangesAsync();

        var rows = new[]
        {
            MakeRow(691, "TEST260001", "A8", "P150", "Sinh viên Test 1"),
            MakeRow(692, "TEST260002", "A8", "P150", "Sinh viên Test 2"),
            MakeRow(693, "TEST260003", "A8", "P150", "Sinh viên Test 3"),
            MakeRow(694, "TEST263300016", "A8", "P150", "Sinh viên Test 4")
        };
        var service = new ResidentImportService(
            context,
            new FixedWorkbookReader(rows),
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        var preview = await service.PreviewAsync(Stream.Null);
        preview.Errors.Should().BeEmpty();
        preview.CanCommit.Should().BeTrue();
        preview.UpdatedRows.Should().Be(4);

        await service.CommitAsync(Stream.Null, warden.Id);

        var oldAccount = await context.Users.SingleAsync(u => u.StudentCode == "TEST263300-16");
        oldAccount.Status.Should().Be(DormFix.Domain.Enums.UserStatus.CheckedOut);
        oldAccount.RoomId.Should().BeNull();

        var newAccount = await context.Users.SingleAsync(u => u.StudentCode == "TEST263300016");
        newAccount.Status.Should().Be(DormFix.Domain.Enums.UserStatus.Active);
        newAccount.Cccd.Should().Be("000000000123");
        newAccount.RoomId.Should().Be(a8p150.Id);

        var activeCount = await context.RoomAssignments.CountAsync(a => a.RoomId == a8p150.Id && a.Status == DormFix.Domain.Enums.RoomAssignmentStatus.Active);
        activeCount.Should().Be(4);
    }

    [Fact]
    public async Task Commit_roster_sync_updates_room_p6_moves_returning_resident_and_removes_absent_occupant_without_affecting_other_rooms()
    {
        var repoRoot = FindRepoRoot();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();
        var warden = new DormFix.Domain.Entities.User
        {
            StudentCode = "WARDEN-P6",
            FullName = "Quản sinh",
            PasswordHash = "hash",
            Role = DormFix.Domain.Enums.UserRole.Warden,
            Status = DormFix.Domain.Enums.UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        context.Users.Add(warden);

        var p1 = await context.Rooms.SingleAsync(r => r.Building!.Code == "A1" && r.RoomNumber == "P1");
        var p6 = await context.Rooms.SingleAsync(r => r.Building!.Code == "A1" && r.RoomNumber == "P6");

        // Another room untouched by the P6 sync
        context.Users.Add(new DormFix.Domain.Entities.User
        {
            StudentCode = "TESTP10001",
            FullName = "Sinh viên P1",
            PasswordHash = "hash",
            Role = DormFix.Domain.Enums.UserRole.Student,
            Status = DormFix.Domain.Enums.UserStatus.Active,
            Gender = DormFix.Domain.Enums.Gender.Male,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            RoomId = p1.Id
        });
        context.RoomAssignments.Add(new DormFix.Domain.Entities.RoomAssignment
        {
            StudentMssv = "TESTP10001",
            RoomId = p1.Id,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = DormFix.Domain.Enums.RoomAssignmentStatus.Active
        });

        // Pre-populate P6 with 6 existing residents + an absent resident, while returning resident starts CheckedOut.
        var initialP6 = new[]
        {
            ("TESTP60001", "Sinh viên P6 01"),
            ("TESTP60002", "Sinh viên P6 02"),
            ("TESTP60003", "Sinh viên P6 03"),
            ("TESTP60004", "Sinh viên P6 04"),
            ("TESTP60005", "Sinh viên P6 Absent"),
            ("TESTP60006", "Sinh viên P6 06"),
            ("TESTP60007", "Sinh viên P6 07")
        };
        foreach (var (code, name) in initialP6)
        {
            context.Users.Add(new DormFix.Domain.Entities.User
            {
                StudentCode = code,
                FullName = name,
                PasswordHash = "hash",
                Role = DormFix.Domain.Enums.UserRole.Student,
                Status = DormFix.Domain.Enums.UserStatus.Active,
                Gender = DormFix.Domain.Enums.Gender.Male,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                RoomId = p6.Id
            });
            context.RoomAssignments.Add(new DormFix.Domain.Entities.RoomAssignment
            {
                StudentMssv = code,
                RoomId = p6.Id,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Status = DormFix.Domain.Enums.RoomAssignmentStatus.Active
            });
        }
        context.Users.Add(new DormFix.Domain.Entities.User
        {
            StudentCode = "TESTP60008",
            FullName = "Sinh viên P6 Returning",
            PasswordHash = "hash",
            Role = DormFix.Domain.Enums.UserRole.Student,
            Status = DormFix.Domain.Enums.UserStatus.CheckedOut,
            Gender = DormFix.Domain.Enums.Gender.Male,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            RoomId = null
        });
        await context.SaveChangesAsync();

        var p6Rows = new[]
        {
            MakeRow(2, "TESTP60001", "A1", "P6", "Sinh viên P6 01", isRoomRosterSync: true),
            MakeRow(3, "TESTP60002", "A1", "P6", "Sinh viên P6 02", isRoomRosterSync: true),
            MakeRow(4, "TESTP60003", "A1", "P6", "Sinh viên P6 03", isRoomRosterSync: true),
            MakeRow(5, "TESTP60004", "A1", "P6", "Sinh viên P6 04", isRoomRosterSync: true),
            MakeRow(6, "TESTP60006", "A1", "P6", "Sinh viên P6 06", isRoomRosterSync: true),
            MakeRow(7, "TESTP60007", "A1", "P6", "Sinh viên P6 07", isRoomRosterSync: true),
            new ResidentImportRow
            {
                RowNumber = 8,
                StudentCode = "TESTP60008",
                FullName = "Sinh viên P6 Returning",
                Gender = "Nam",
                DateOfBirth = "2005-05-15",
                Phone = "0900000008",
                Email = "testp60008@example.test",
                Cccd = "000000000001",
                Hometown = "Tỉnh Kiểm thử",
                ParentName = "Phụ huynh Kiểm thử",
                ParentPhone = "0900000009",
                BuildingCode = "A1",
                RoomNumber = "P6",
                IsRoomRosterSync = true,
                StartDate = "2026-08-20"
            }
        };

        var service = new ResidentImportService(
            context,
            new FixedWorkbookReader(p6Rows),
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        var preview = await service.PreviewAsync(Stream.Null);
        preview.Errors.Should().BeEmpty();
        preview.CanCommit.Should().BeTrue();

        await service.CommitAsync(Stream.Null, warden.Id);

        var a1Rooms = await service.GetRoomMapAsync("A1", floor: 1);
        var syncedP6 = a1Rooms.Single(r => r.RoomNumber == "P6");
        syncedP6.CurrentOccupancy.Should().Be(7);
        syncedP6.Residents.Select(r => r.StudentCode).Should().Contain("TESTP60008");
        syncedP6.Residents.Select(r => r.StudentCode).Should().NotContain("TESTP60005");

        var returningResident = syncedP6.Residents.Single(r => r.StudentCode == "TESTP60008");
        returningResident.Cccd.Should().Be("000000000001");
        returningResident.Hometown.Should().Be("Tỉnh Kiểm thử");
        returningResident.ParentName.Should().Be("Phụ huynh Kiểm thử");
        returningResident.ParentPhone.Should().Be("0900000009");

        var absentResident = await context.Users.SingleAsync(u => u.StudentCode == "TESTP60005");
        absentResident.Status.Should().Be(DormFix.Domain.Enums.UserStatus.CheckedOut);
        absentResident.RoomId.Should().BeNull();

        // Untouched room P1 must remain intact.
        var untouchedP1 = a1Rooms.Single(r => r.RoomNumber == "P1");
        untouchedP1.Residents.Select(r => r.StudentCode).Should().ContainSingle().Which.Should().Be("TESTP10001");
    }

    [Fact]
    public async Task PreviewAsync_resolves_A3_TH_TO_and_basement_aliases_against_seeded_topology()
    {
        var repoRoot = FindRepoRoot();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();

        var rows = new[]
        {
            MakeRow(2, "TEST2601", "A3", "A3 TH TO"),
            MakeRow(3, "TEST2602", "A3", "TH TO"),
            MakeRow(4, "TEST2603", "A3", "TH BE"),
            MakeRow(5, "TEST2604", "A4", "TH BÉ"),
            MakeRow(6, "TEST2605", "A4", "TH2 A4"),
            MakeRow(7, "TEST2606", "A6", "TH BÉ"),
            MakeRow(8, "TEST2607", "A7", "TH BE")
        };
        var service = new ResidentImportService(
            context,
            new FixedWorkbookReader(rows),
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        var preview = await service.PreviewAsync(Stream.Null);

        preview.Errors.Should().BeEmpty();
        preview.CanCommit.Should().BeTrue();
    }

    [Theory]
    [InlineData("P210\nĐH\n8/8", true, false)]
    [InlineData("P211\nĐHNL\n5/5", true, true)]
    [InlineData("P36\nDHNL\n6/6", true, true)]
    [InlineData("P38\n6/6\nNLĐH", true, true)]
    [InlineData("P114\nNL\n6/6", false, true)]
    [InlineData("P1\n7/7\n", false, false)]
    [InlineData("Điều hòa, Nóng lạnh", true, true)]
    public void ParseRoomAmenities_detects_air_conditioner_and_water_heater_tags(string rawLabel, bool expectedAc, bool expectedWh)
    {
        var (hasAc, hasWh) = ExcelService.ParseRoomAmenities(rawLabel);
        hasAc.Should().Be(expectedAc);
        hasWh.Should().Be(expectedWh);
    }

    [Fact]
    public async Task CommitAsync_persists_room_amenities_and_returns_them_in_room_map()
    {
        var repoRoot = FindRepoRoot();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();
        var warden = new DormFix.Domain.Entities.User
        {
            StudentCode = "WARDEN-AMENITY",
            FullName = "Quản sinh",
            PasswordHash = "hash",
            Role = DormFix.Domain.Enums.UserRole.Warden,
            Status = DormFix.Domain.Enums.UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        context.Users.Add(warden);
        await context.SaveChangesAsync();

        var rows = new[]
        {
            new ResidentImportRow
            {
                RowNumber = 2,
                StudentCode = "DTC26000001",
                FullName = "Nguyễn Văn Test",
                Gender = "Nam",
                DateOfBirth = "2006-01-10",
                Phone = "0912345678",
                Email = "DTC26000001@ms.ictu.edu.vn",
                BuildingCode = "A5",
                RoomNumber = "THA5",
                RoomCapacity = 6,
                HasAirConditioner = true,
                HasWaterHeater = true,
                StartDate = "2026-08-20"
            }
        };

        var service = new ResidentImportService(
            context,
            new FixedWorkbookReader(rows),
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        // Downgrade capacity in DB to 5 first to confirm CommitAsync updates it from Excel's 6/6 declaration.
        var thA5Entity = await context.Rooms.SingleAsync(r => r.Building!.Code == "A5" && r.RoomNumber == "THA5");
        thA5Entity.Capacity = 5;
        await context.SaveChangesAsync();

        await service.CommitAsync(Stream.Null, warden.Id);

        var rooms = await service.GetRoomMapAsync("A5", floor: 0);
        var thA5 = rooms.Single(r => r.RoomNumber == "THA5");
        thA5.Capacity.Should().Be(6);
        thA5.HasAirConditioner.Should().BeTrue();
        thA5.HasWaterHeater.Should().BeTrue();
    }

    [Fact]
    public async Task Commit_microsoft_forms_export_imports_directly_and_preserves_existing_roommates()
    {
        var repoRoot = FindRepoRoot();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();

        var warden = new DormFix.Domain.Entities.User
        {
            StudentCode = "WARDEN-FORMS",
            FullName = "Quản sinh",
            PasswordHash = "hash",
            Role = DormFix.Domain.Enums.UserRole.Warden,
            Status = DormFix.Domain.Enums.UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        context.Users.Add(warden);

        var a1p14 = await context.Rooms.SingleAsync(r => r.Building!.Code == "A1" && r.RoomNumber == "P14");
        context.Users.Add(new DormFix.Domain.Entities.User
        {
            StudentCode = "DTC25000001",
            FullName = "Bạn cùng phòng hiện hữu",
            PasswordHash = "hash",
            Role = DormFix.Domain.Enums.UserRole.Student,
            Status = DormFix.Domain.Enums.UserStatus.Active,
            Gender = DormFix.Domain.Enums.Gender.Male,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            RoomId = a1p14.Id
        });
        context.RoomAssignments.Add(new DormFix.Domain.Entities.RoomAssignment
        {
            StudentMssv = "DTC25000001",
            RoomId = a1p14.Id,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = DormFix.Domain.Enums.RoomAssignmentStatus.Active
        });
        await context.SaveChangesAsync();

        var workbookBytes = BuildMinimalXlsxBytes([
            ["ID", "Start time", "Completion time", "Email", "Name", "Tòa", "Phòng", "Mã SV", "Họ và tên", "Giới tính", "Ngày sinh", "Số điện thoại", "Số CCCD", "Quê quán", "Dân tộc", "Họ tên phụ huynh", "SĐT phụ huynh"],
            ["1", "12/14/2026 9:00:00", "12/14/2026 9:03:00", "dtc26990001@ms.ictu.edu.vn", "Form Name 1", "A1", "Phòng 14", "DTC26990001", "Trần Văn Bổ Sung", "Nam", "2006-05-15", "0912345678", "019206000111", "Thái Nguyên", "Kinh", "Trần Văn Cha", "0988111222"],
            ["2", "12/14/2026 9:05:00", "12/14/2026 9:07:00", "anonymous", "", "A1", "A1-P14", "DTC26990002", "Lê Thị Xác Thực", "Nữ", "5/15/2006 12:00:00 AM", "0912345679", "019206000222", "Bắc Giang", "Tày", "Lê Văn Cha", "0988333444"]
        ]);

        var excelService = new ExcelService();
        await using var readStream = new MemoryStream(workbookBytes);
        var parsedRows = await excelService.ReadAsync(readStream);
        parsedRows.Should().HaveCount(2);
        parsedRows.Should().OnlyContain(r => !r.IsRoomRosterSync);
        parsedRows[0].Email.Should().Be("dtc26990001@ms.ictu.edu.vn");
        parsedRows[0].Cccd.Should().Be("019206000111");
        parsedRows[1].Email.Should().Be("DTC26990002@ms.ictu.edu.vn");
        parsedRows[1].EmailAutoGenerated.Should().BeTrue();

        var service = new ResidentImportService(
            context,
            excelService,
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        await using var previewStream = new MemoryStream(workbookBytes);
        var preview = await service.PreviewAsync(previewStream);
        preview.Errors.Should().BeEmpty();
        preview.CanCommit.Should().BeTrue();
        preview.AcceptedRows.Should().Be(2);

        await using var commitStream = new MemoryStream(workbookBytes);
        var commit = await service.CommitAsync(commitStream, warden.Id);
        commit.CreatedRows.Should().Be(2);

        var existingRoommate = await context.Users.SingleAsync(u => u.StudentCode == "DTC25000001");
        existingRoommate.Status.Should().Be(DormFix.Domain.Enums.UserStatus.Active);
        existingRoommate.RoomId.Should().Be(a1p14.Id);

        var activeInP14 = await context.RoomAssignments
            .Where(a => a.RoomId == a1p14.Id && a.Status == DormFix.Domain.Enums.RoomAssignmentStatus.Active)
            .Select(a => a.StudentMssv)
            .ToListAsync();
        activeInP14.Should().BeEquivalentTo(["DTC25000001", "DTC26990001", "DTC26990002"]);
    }

    [Fact]
    public async Task PreviewAsync_accepts_generated_form_supplement_template_workbook()
    {
        var repoRoot = FindRepoRoot();
        var templatePath = Path.Combine(repoRoot, "Mau_Bo_Sung_Tam_Tru_Form.xlsx");
        if (!File.Exists(templatePath)) return;

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = Path.Combine(repoRoot, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
        (await ResidencyTopologySeeder.SeedAsync(context, topologyPath)).Should().BeTrue();

        var excelService = new ExcelService();
        await using var rawStream = new FileStream(templatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var rows = await excelService.ReadAsync(rawStream);
        rows.Should().HaveCount(1);
        rows[0].IsRoomRosterSync.Should().BeFalse();

        var service = new ResidentImportService(
            context,
            excelService,
            new ResidentCredentialService(new PasswordHasher()),
            new NoOpCredentialEmailSender(),
            credentialIssuanceApproved: true);

        await using var previewStream = new FileStream(templatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var preview = await service.PreviewAsync(previewStream);
        preview.Errors.Should().BeEmpty();
        preview.CanCommit.Should().BeTrue();
    }

    private static byte[] BuildMinimalXlsxBytes(string[][] rows)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            static void WriteEntry(ZipArchive zip, string path, string content)
            {
                var entry = zip.CreateEntry(path);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }

            WriteEntry(archive, "[Content_Types].xml",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""");
            WriteEntry(archive, "_rels/.rels",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            WriteEntry(archive, "xl/workbook.xml",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            WriteEntry(archive, "xl/_rels/workbook.xml.rels",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");

            var sheetBuilder = new StringBuilder();
            sheetBuilder.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            for (var r = 0; r < rows.Length; r++)
            {
                sheetBuilder.Append($"""<row r="{r + 1}">""");
                for (var c = 0; c < rows[r].Length; c++)
                {
                    var col = ColumnLetter(c + 1);
                    var escaped = SecurityElement.Escape(rows[r][c]) ?? string.Empty;
                    sheetBuilder.Append($"""<c r="{col}{r + 1}" t="inlineStr"><is><t>{escaped}</t></is></c>""");
                }
                sheetBuilder.Append("</row>");
            }
            sheetBuilder.Append("</sheetData></worksheet>");
            WriteEntry(archive, "xl/worksheets/sheet1.xml", sheetBuilder.ToString());
        }
        return stream.ToArray();
    }

    private static string ColumnLetter(int columnNumber)
    {
        var result = string.Empty;
        while (columnNumber > 0)
        {
            var rem = (columnNumber - 1) % 26;
            result = (char)('A' + rem) + result;
            columnNumber = (columnNumber - 1) / 26;
        }
        return result;
    }

    private static ResidentImportRow MakeRow(int rowNumber, string studentCode, string buildingCode, string roomNumber, string? fullName = null, bool isRoomRosterSync = false) => new()
    {
        RowNumber = rowNumber,
        StudentCode = studentCode,
        FullName = fullName ?? $"Sinh viên {studentCode}",
        Gender = "Nữ",
        DateOfBirth = "2006-05-15",
        Phone = "0912345678",
        Email = $"{studentCode}@ms.ictu.edu.vn",
        BuildingCode = buildingCode,
        RoomNumber = roomNumber,
        IsRoomRosterSync = isRoomRosterSync,
        StartDate = "2026-08-20"
    };

    private sealed class FixedWorkbookReader(IReadOnlyList<ResidentImportRow> rows) : IResidentWorkbookReader
    {
        public Task<IReadOnlyList<ResidentImportRow>> ReadAsync(Stream workbook, CancellationToken cancellationToken = default)
            => Task.FromResult(rows);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    private sealed class NoOpCredentialEmailSender : IResidentCredentialEmailSender
    {
        public bool IsConfigured => true;
        public Task SendInitialCredentialAsync(string email, string studentCode, string temporaryPassword, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
