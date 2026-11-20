using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DormFix.UnitTests.Infrastructure;

internal sealed class UnitTestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private UnitTestDatabase(DormFixDbContext context, SqliteConnection connection)
    {
        Context = context;
        _connection = connection;
    }

    public DormFixDbContext Context { get; }
    public int WardenId { get; private set; }

    public static async Task<UnitTestDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var buildings = Enumerable.Range(1, 11).Select(index =>
        {
            var rooms = new List<Room>
            {
                new() { RoomNumber = "101", Floor = 1, Capacity = 4 },
                new() { RoomNumber = "102", Floor = 1, Capacity = 1 }
            };
            return new Building
            {
                Code = $"A{index}",
                Name = $"Tòa A{index}",
                Area = index <= 6 ? BuildingArea.South : BuildingArea.North,
                DesignatedGender = index % 2 == 0 ? Gender.Female : Gender.Male,
                TotalRooms = rooms.Count,
                Capacity = rooms.Sum(room => room.Capacity),
                Rooms = rooms
            };
        }).ToArray();
        context.Buildings.AddRange(buildings);
        context.EquipmentCategories.Add(new EquipmentCategory
        {
            Name = "Nước",
            DefaultPriority = PriorityLevel.High,
            IsActive = true
        });
        await context.SaveChangesAsync();

        var database = new UnitTestDatabase(context, connection);
        var warden = new User
        {
            StudentCode = "WARDEN-UNIT",
            FullName = "Quản sinh kiểm thử",
            PasswordHash = "test-hash",
            Role = UserRole.Warden,
            Status = UserStatus.Active,
            SecurityStamp = Guid.NewGuid().ToString("N")
        };
        context.Users.Add(warden);
        await context.SaveChangesAsync();
        database.WardenId = warden.Id;
        return database;
    }

    public async Task<User> AddStudentAsync(string studentCode, string buildingCode = "A1", string roomNumber = "101", Gender gender = Gender.Male)
    {
        var room = await Context.Rooms.Include(item => item.Building)
            .SingleAsync(item => item.Building!.Code == buildingCode && item.RoomNumber == roomNumber);
        var student = new User
        {
            StudentCode = studentCode,
            FullName = $"Sinh viên {studentCode}",
            PasswordHash = "test-hash",
            Role = UserRole.Student,
            Status = UserStatus.Active,
            Gender = gender,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            RoomId = room.Id,
            Email = $"{studentCode}@example.test",
            Phone = "+84912345678"
        };
        Context.Users.Add(student);
        Context.RoomAssignments.Add(new RoomAssignment
        {
            StudentMssv = studentCode,
            Student = student,
            RoomId = room.Id,
            Room = room,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = RoomAssignmentStatus.Active
        });
        await Context.SaveChangesAsync();
        return student;
    }

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
