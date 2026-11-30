using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using DormFix.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DormFix.UnitTests.Infrastructure;

public sealed class SqliteStudentAccountStoreTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DormFixDbContext _dormFixContext;
    private readonly StudentAccountsDbContext _studentContext;
    private readonly SqliteStudentAccountStore _store;

    public SqliteStudentAccountStoreTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var dormFixOptions = new DbContextOptionsBuilder<DormFixDbContext>()
            .UseSqlite(_connection)
            .Options;
        _dormFixContext = new DormFixDbContext(dormFixOptions);
        _dormFixContext.Database.EnsureCreated();

        var studentOptions = new DbContextOptionsBuilder<StudentAccountsDbContext>()
            .UseSqlite(_connection)
            .Options;
        _studentContext = new StudentAccountsDbContext(studentOptions);
        _store = new SqliteStudentAccountStore(_studentContext);
    }

    [Fact]
    public async Task FindByCodeAsync_returns_student_account_with_all_mapped_columns()
    {
        var student = new User
        {
            StudentCode = "TESTMSSV01",
            FullName = "Nguyễn Văn Test",
            Email = "testmssv01@ms.ictu.edu.vn",
            PasswordHash = "hash123",
            Role = UserRole.Student,
            Status = UserStatus.Active,
            MustChangePassword = true,
            SecurityStamp = "stamp-01",
            Gender = Gender.Male,
            DateOfBirth = new DateOnly(2004, 5, 20),
            Phone = "0987654321",
            Nationality = "Việt Nam",
            Cccd = "001204000123",
            Hometown = "Thái Nguyên",
            Ethnicity = "Kinh",
            ParentName = "Nguyễn Văn Bố",
            ParentPhone = "0912345678",
            CreatedAt = DateTime.UtcNow
        };
        _dormFixContext.Users.Add(student);
        await _dormFixContext.SaveChangesAsync();

        var result = await _store.FindByCodeAsync("testmssv01");

        result.Should().NotBeNull();
        result!.StudentCode.Should().Be("TESTMSSV01");
        result.FullName.Should().Be("Nguyễn Văn Test");
        result.Email.Should().Be("testmssv01@ms.ictu.edu.vn");
        result.Role.Should().Be(UserRole.Student);
        result.Status.Should().Be(UserStatus.Active);
        result.MustChangePassword.Should().BeTrue();
        result.SecurityStamp.Should().Be("stamp-01");
        result.Phone.Should().Be("0987654321");
    }

    [Fact]
    public async Task GetActiveAssignmentAsync_joins_rooms_and_buildings_without_column_errors()
    {
        var building = new Building
        {
            Code = "A1",
            Name = "Tòa A1",
            Area = BuildingArea.South,
            DesignatedGender = Gender.Male,
            TotalRooms = 1,
            Capacity = 4
        };
        _dormFixContext.Buildings.Add(building);
        await _dormFixContext.SaveChangesAsync();

        var room = new Room
        {
            BuildingId = building.Id,
            RoomNumber = "101",
            Floor = 1,
            Capacity = 4,
            CurrentOccupancy = 1,
            ConfiguredStatus = RoomStatus.Available
        };
        _dormFixContext.Rooms.Add(room);
        await _dormFixContext.SaveChangesAsync();

        var student = new User
        {
            StudentCode = "TESTMSSV02",
            FullName = "Trần Thị Test",
            Email = "testmssv02@ms.ictu.edu.vn",
            PasswordHash = "hash123",
            Role = UserRole.Student,
            Status = UserStatus.Active,
            SecurityStamp = "stamp-02"
        };
        _dormFixContext.Users.Add(student);
        await _dormFixContext.SaveChangesAsync();

        var assignment = new RoomAssignment
        {
            StudentMssv = student.StudentCode,
            RoomId = room.Id,
            StartDate = new DateOnly(2026, 9, 1),
            Status = RoomAssignmentStatus.Active
        };
        _dormFixContext.RoomAssignments.Add(assignment);
        await _dormFixContext.SaveChangesAsync();

        var result = await _store.GetActiveAssignmentAsync("TESTMSSV02");

        result.Should().NotBeNull();
        result!.StudentMssv.Should().Be("TESTMSSV02");
        result.Room.Should().NotBeNull();
        result.Room!.RoomNumber.Should().Be("101");
        result.Room.Building.Should().NotBeNull();
        result.Room.Building!.Code.Should().Be("A1");
    }

    [Fact]
    public async Task UpdateSecurityAsync_updates_security_stamp_and_hash_successfully()
    {
        var student = new User
        {
            StudentCode = "TESTMSSV03",
            FullName = "Lê Văn C",
            Email = "testmssv03@ms.ictu.edu.vn",
            PasswordHash = "oldhash",
            Role = UserRole.Student,
            Status = UserStatus.Active,
            MustChangePassword = true,
            SecurityStamp = "stamp-old"
        };
        _dormFixContext.Users.Add(student);
        await _dormFixContext.SaveChangesAsync();

        var success = await _store.UpdateSecurityAsync(
            student.Id,
            "stamp-old",
            "newhash123",
            false,
            "stamp-new");

        success.Should().BeTrue();

        var updated = await _store.FindByCodeAsync("TESTMSSV03");
        updated.Should().NotBeNull();
        updated!.PasswordHash.Should().Be("newhash123");
        updated.MustChangePassword.Should().BeFalse();
        updated.SecurityStamp.Should().Be("stamp-new");
    }

    [Fact]
    public async Task FindByCodeAsync_against_actual_dormfix_db_does_not_throw_and_returns_student()
    {
        var dbPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../database/dormfix.db"));
        if (!File.Exists(dbPath)) return;

        var options = new DbContextOptionsBuilder<StudentAccountsDbContext>()
            .UseSqlite($"Data Source={dbPath};Mode=ReadOnly")
            .Options;
        await using var context = new StudentAccountsDbContext(options);
        var store = new SqliteStudentAccountStore(context);

        // 1. Non-existent student should return null without SQL error
        var notFound = await store.FindByCodeAsync("TESTA1P9");
        notFound.Should().BeNull();

        // 2. Existing student lookup (resolved dynamically from local DB if present)
        var sampleStudent = await context.StudentAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Role == (int)UserRole.Student && account.Email != null);
        if (sampleStudent is null) return;

        var existing = await store.FindByCodeAsync(sampleStudent.StudentCode);
        existing.Should().NotBeNull();
        existing!.StudentCode.Should().Be(sampleStudent.StudentCode);
        existing.Email.Should().Be(sampleStudent.Email);

        // 3. Active assignment lookup
        var assignment = await store.GetActiveAssignmentAsync(sampleStudent.StudentCode);
        if (assignment is not null)
        {
            assignment.Room.Should().NotBeNull();
            assignment.Room!.Building.Should().NotBeNull();
        }

        // 4. Case-insensitive email lookup for Microsoft SSO
        var byEmail = await store.FindByEmailAsync(sampleStudent.Email!.ToUpperInvariant());
        byEmail.Should().NotBeNull();
        byEmail!.StudentCode.Should().Be(sampleStudent.StudentCode);
    }

    [Fact]
    public async Task FindByEmailAsync_matches_student_email_case_insensitively()
    {
        var student = new User
        {
            StudentCode = "TESTMSSV04",
            FullName = "Nguyễn Văn Test",
            Email = "testmssv04@ms.ictu.edu.vn",
            PasswordHash = "hash123",
            Role = UserRole.Student,
            Status = UserStatus.Active,
            SecurityStamp = "stamp-ms"
        };
        _dormFixContext.Users.Add(student);
        await _dormFixContext.SaveChangesAsync();

        var found = await _store.FindByEmailAsync("  TESTMSSV04@MS.ICTU.EDU.VN ");
        found.Should().NotBeNull();
        found!.StudentCode.Should().Be("TESTMSSV04");

        var missing = await _store.FindByEmailAsync("unknown@ms.ictu.edu.vn");
        missing.Should().BeNull();
    }

    public async ValueTask DisposeAsync()
    {
        await _dormFixContext.DisposeAsync();
        await _studentContext.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
