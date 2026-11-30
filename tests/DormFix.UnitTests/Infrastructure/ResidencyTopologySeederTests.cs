using DormFix.Infrastructure.Data;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DormFix.UnitTests.Infrastructure;

public sealed class ResidencyTopologySeederTests
{
    [Fact]
    public async Task SeedAsync_loads_approved_residency_topology_json_with_room_capacities_up_to_eight()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = FindTopologySeedPath();
        var seeded = await ResidencyTopologySeeder.SeedAsync(context, topologyPath);

        seeded.Should().BeTrue();
        (await context.Buildings.CountAsync()).Should().Be(11);
        (await context.Rooms.MaxAsync(room => room.Capacity)).Should().Be(8);
        (await context.Rooms.CountAsync(room => room.HasAirConditioner)).Should().BeGreaterThan(0);
        (await context.Rooms.CountAsync(room => room.HasWaterHeater)).Should().BeGreaterThan(0);
        (await ResidencyTopologySeeder.IsComplete(context)).Should().BeTrue();
    }

    [Fact]
    public async Task SeedAsync_backfills_room_amenities_on_existing_database_when_unset()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var topologyPath = FindTopologySeedPath();
        await ResidencyTopologySeeder.SeedAsync(context, topologyPath);
        await context.Rooms.ExecuteUpdateAsync(setters => setters
            .SetProperty(r => r.HasAirConditioner, false)
            .SetProperty(r => r.HasWaterHeater, false));
        context.ChangeTracker.Clear();

        await ResidencyTopologySeeder.SeedAsync(context, topologyPath);

        var p210 = await context.Rooms.SingleAsync(r => r.Building!.Code == "A11" && r.RoomNumber == "P210");
        var p211 = await context.Rooms.SingleAsync(r => r.Building!.Code == "A11" && r.RoomNumber == "P211");
        p210.HasAirConditioner.Should().BeTrue();
        p210.HasWaterHeater.Should().BeFalse();
        p211.HasAirConditioner.Should().BeTrue();
        p211.HasWaterHeater.Should().BeTrue();

        var a1Rooms = await context.Rooms.Where(r => r.Building!.Code == "A1").ToListAsync();
        a1Rooms.Should().HaveCount(18);
        a1Rooms.Should().OnlyContain(r => r.HasAirConditioner && r.HasWaterHeater);
    }

    [Fact]
    public void EfCore_model_matches_latest_migration_snapshot_without_pending_changes()
    {
        var options = new DbContextOptionsBuilder<DormFixDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=DormFixCheck;Trusted_Connection=True;")
            .Options;
        using var context = new DormFixDbContext(options);

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    [Fact]
    public async Task SeedAsync_rejects_room_capacity_above_eight()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DormFixDbContext>().UseSqlite(connection).Options;
        await using var context = new DormFixDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var tempFile = Path.GetTempFileName();
        try
        {
            var json = await File.ReadAllTextAsync(FindTopologySeedPath());
            var invalidJson = json.Replace("\"capacity\": 8", "\"capacity\": 9", StringComparison.Ordinal);
            await File.WriteAllTextAsync(tempFile, invalidJson);

            var act = () => ResidencyTopologySeeder.SeedAsync(context, tempFile);

            await act.Should().ThrowAsync<InvalidDataException>();
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    private static string FindTopologySeedPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "DormFix.Infrastructure", "Data", "Seed", "residency-topology.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate src/DormFix.Infrastructure/Data/Seed/residency-topology.json.");
    }
}
