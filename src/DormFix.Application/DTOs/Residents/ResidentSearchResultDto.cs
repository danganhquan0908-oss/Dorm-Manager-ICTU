namespace DormFix.Application.DTOs.Residents;

public sealed class ResidentSearchResultDto
{
    public string StudentCode { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string? Gender { get; init; }
    public DateOnly? DateOfBirth { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Hometown { get; init; }
    public string? Cccd { get; init; }
    public string? ParentName { get; init; }
    public string? ParentPhone { get; init; }
    public string? Nationality { get; init; }
    public string Status { get; init; } = string.Empty;
    public int? RoomId { get; init; }
    public string? RoomNumber { get; init; }
    public int? Floor { get; init; }
    public string? BuildingCode { get; init; }
    public string? BuildingName { get; init; }
}
