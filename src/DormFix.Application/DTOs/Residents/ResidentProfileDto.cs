using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Residents;

public sealed class ResidentProfileDto
{
    public string StudentCode { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public Gender? Gender { get; init; }
    public DateOnly? DateOfBirth { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Nationality { get; init; }
    public string? Cccd { get; init; }
    public string? Hometown { get; init; }
    public string? Ethnicity { get; init; }
    public string? ParentName { get; init; }
    public string? ParentPhone { get; init; }
    public UserStatus Status { get; init; }
    public int? RoomId { get; init; }
    public string? RoomNumber { get; init; }
    public int? Floor { get; init; }
    public string? BuildingCode { get; init; }
    public string? BuildingName { get; init; }
}
