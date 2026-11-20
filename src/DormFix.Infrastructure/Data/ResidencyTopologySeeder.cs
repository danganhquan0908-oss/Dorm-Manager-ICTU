using System.Text.Json;
using DormFix.Domain.Entities;
using DormFix.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DormFix.Infrastructure.Data;

/// <summary>
/// Loads only an explicitly approved, non-personal A1-A11 room roster. No room list is inferred.
/// </summary>
public static class ResidencyTopologySeeder
{
    private static readonly string[] ExpectedCodes = Enumerable.Range(1, 11).Select(index => $"A{index}").ToArray();

    public static async Task<bool> SeedAsync(DormFixDbContext context, string path, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            logger?.LogWarning("Resident import remains disabled: no approved residency topology file exists at {Path}.", path);
            return false;
        }

        await using var stream = File.OpenRead(path);
        var topology = await JsonSerializer.DeserializeAsync<TopologyDocument>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web), cancellationToken);
        if (topology is null || !topology.Approved || string.IsNullOrWhiteSpace(topology.ApprovedBy) || topology.ApprovedAt is null)
        {
            logger?.LogWarning("Resident import remains disabled: the A1-A11 topology file has no verified Warden approval.");
            return false;
        }
        Validate(topology);

        if (await context.Buildings.AnyAsync(cancellationToken))
        {
            logger?.LogWarning("Residency topology was not seeded because building records already exist; reconcile the approved roster through a reviewed database migration.");
            return await IsComplete(context, cancellationToken);
        }

        var buildings = topology!.Buildings.Select(building => new Building
        {
            Code = building.Code.Trim().ToUpperInvariant(),
            Name = building.Name.Trim(),
            Area = Enum.Parse<BuildingArea>(building.Area, ignoreCase: true),
            DesignatedGender = Enum.Parse<Gender>(building.DesignatedGender, ignoreCase: true),
            TotalRooms = building.Rooms.Count,
            Capacity = building.Rooms.Sum(room => room.Capacity),
            Rooms = building.Rooms.Select(room => new Room
            {
                RoomNumber = NormalizeRoom(room.RoomNumber),
                Floor = room.Floor,
                Capacity = room.Capacity
            }).ToList()
        }).ToList();

        await context.Buildings.AddRangeAsync(buildings, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        logger?.LogInformation("Seeded approved A1-A11 residency topology from {Path}.", path);
        return true;
    }

    public static async Task<bool> IsComplete(DormFixDbContext context, CancellationToken cancellationToken = default)
    {
        var buildings = await context.Buildings.Include(building => building.Rooms).ToListAsync(cancellationToken);
        var byCode = buildings.ToDictionary(building => building.Code, StringComparer.OrdinalIgnoreCase);
        return buildings.Count == ExpectedCodes.Length
            && ExpectedCodes.All(code => byCode.TryGetValue(code, out var building)
            && building.TotalRooms > 0
            && building.Rooms.Count == building.TotalRooms
            && building.Rooms.All(room => room.Capacity is >= 1 and <= 4));
    }

    private static void Validate(TopologyDocument? topology)
    {
        if (topology is null) throw new InvalidDataException("Topology không hợp lệ.");
        if (topology.Buildings.Count != ExpectedCodes.Length
            || !topology.Buildings.Select(building => building.Code.Trim().ToUpperInvariant()).Order(StringComparer.Ordinal).SequenceEqual(ExpectedCodes.Order(StringComparer.Ordinal)))
            throw new InvalidDataException("Topology phải chứa chính xác danh mục tòa A1-A11 đã được duyệt.");

        foreach (var building in topology.Buildings)
        {
            if (string.IsNullOrWhiteSpace(building.Name) || building.Rooms.Count == 0)
                throw new InvalidDataException($"Tòa {building.Code} phải có tên và ít nhất một phòng thực tế.");
            if (!Enum.TryParse<BuildingArea>(building.Area, true, out _)
                || !Enum.TryParse<Gender>(building.DesignatedGender, true, out _))
                throw new InvalidDataException($"Tòa {building.Code} có khu vực hoặc giới tính được chỉ định không hợp lệ.");
            if (building.Rooms.Any(room => string.IsNullOrWhiteSpace(room.RoomNumber) || room.Floor < 0 || room.Capacity is < 1 or > 4))
                throw new InvalidDataException($"Tòa {building.Code} có phòng với tầng hoặc sức chứa không hợp lệ.");
            var roomNumbers = building.Rooms.Select(room => NormalizeRoom(room.RoomNumber)).ToArray();
            if (roomNumbers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != roomNumbers.Length)
                throw new InvalidDataException($"Tòa {building.Code} có số phòng trùng lặp.");
        }
    }

    private static string NormalizeRoom(string roomNumber) => roomNumber.Trim();

    private sealed class TopologyDocument
    {
        public TopologyDocument() { }
        public bool Approved { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedAt { get; set; }
        public List<TopologyBuilding> Buildings { get; set; } = [];
    }

    private sealed class TopologyBuilding
    {
        public TopologyBuilding() { }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Area { get; set; } = string.Empty;
        public string DesignatedGender { get; set; } = string.Empty;
        public List<TopologyRoom> Rooms { get; set; } = [];
    }

    private sealed class TopologyRoom
    {
        public TopologyRoom() { }
        public string RoomNumber { get; set; } = string.Empty;
        public int Floor { get; set; }
        public int Capacity { get; set; } = 4;
    }
}
