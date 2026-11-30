using DormFix.Application.Interfaces;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using DormFix.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DormFix.Api.Testing;

/// <summary>Creates synthetic identities and rooms only for an explicitly isolated Development test database.</summary>
internal static class PlaywrightTestDataSeeder
{
    public static async Task SeedAsync(DormFixDbContext context, IPasswordHasher passwordHasher, CancellationToken cancellationToken = default)
    {
        if (await context.Users.AnyAsync(cancellationToken)) return;

        var seedPassword = Environment.GetEnvironmentVariable("DormFix__Testing__SeedPassword");
        if (string.IsNullOrWhiteSpace(seedPassword))
            throw new InvalidOperationException("Set DormFix__Testing__SeedPassword for isolated Playwright test seeding.");

        var buildings = Enumerable.Range(1, 11).Select(index => new Building
        {
            Code = $"A{index}",
            Name = $"Tòa A{index}",
            Area = index <= 6 ? BuildingArea.South : BuildingArea.North,
            DesignatedGender = index % 2 == 0 ? Gender.Female : Gender.Male,
            TotalRooms = 1,
            Capacity = 4,
            Rooms =
            [
                new Room
                {
                    RoomNumber = "101",
                    Floor = 1,
                    Capacity = 4,
                    QrToken = $"e2e-room-a{index}-101"
                }
            ]
        }).ToArray();
        context.Buildings.AddRange(buildings);
        await context.SaveChangesAsync(cancellationToken);

        var studentRoom = buildings[0].Rooms.Single();
        var otherStudentRoom = buildings[1].Rooms.Single();
        var warden = CreateUser("QS001", "Quản sinh E2E", seedPassword, UserRole.Warden, null);
        var student = CreateUser("20210001", "Nguyễn Văn A", seedPassword, UserRole.Student, studentRoom.Id, Gender.Male);
        var otherStudent = CreateUser("20224567", "Trần Văn B", seedPassword, UserRole.Student, otherStudentRoom.Id, Gender.Female);
        context.Users.AddRange(warden, student, otherStudent);
        context.RoomAssignments.AddRange(
            CreateAssignment(student, studentRoom),
            CreateAssignment(otherStudent, otherStudentRoom));
        await context.SaveChangesAsync(cancellationToken);

        User CreateUser(string code, string name, string password, UserRole role, int? roomId, Gender? gender = null) => new()
        {
            StudentCode = code,
            FullName = name,
            PasswordHash = passwordHasher.HashPassword(password),
            Role = role,
            Status = UserStatus.Active,
            MustChangePassword = false,
            SecurityStamp = Guid.NewGuid().ToString("N"),
            Gender = gender,
            RoomId = roomId,
            Phone = "+84900000000",
            Email = $"{code}@example.test"
        };

        static RoomAssignment CreateAssignment(User user, Room room) => new()
        {
            StudentMssv = user.StudentCode,
            Student = user,
            RoomId = room.Id,
            Room = room,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Status = RoomAssignmentStatus.Active
        };
    }
}
