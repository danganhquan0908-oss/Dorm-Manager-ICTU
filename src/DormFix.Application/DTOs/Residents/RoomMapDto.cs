namespace DormFix.Application.DTOs.Residents;

public sealed class RoomMapDto
{
    public int RoomId { get; init; }
    public string BuildingCode { get; init; } = string.Empty;
    public string BuildingName { get; init; } = string.Empty;
    public string RoomNumber { get; init; } = string.Empty;
    public int Floor { get; init; }
    public int Capacity { get; init; }
    public int CurrentOccupancy { get; init; }
    public int AvailableCapacity => Math.Max(0, Capacity - CurrentOccupancy);
    public bool HasAirConditioner { get; init; }
    public bool HasWaterHeater { get; init; }
    public string Status { get; init; } = string.Empty;
    public IReadOnlyList<RoomResidentDto> Residents { get; init; } = Array.Empty<RoomResidentDto>();
}

public sealed class RoomResidentDto
{
    public string StudentCode { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string? Gender { get; init; }
    public DateOnly? DateOfBirth { get; init; }
    public string? Hometown { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Cccd { get; init; }
    public string? ParentName { get; init; }
    public string? ParentPhone { get; init; }
    public string? Nationality { get; init; }
}
