namespace DormFix.Application.DTOs.Residents;

public sealed class ResidentImportRow
{
    public int RowNumber { get; init; }
    public string StudentCode { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string Gender { get; init; } = string.Empty;
    public string DateOfBirth { get; init; } = string.Empty;
    public string Phone { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string Nationality { get; init; } = string.Empty;
    public string BuildingCode { get; init; } = string.Empty;
    public string RoomNumber { get; init; } = string.Empty;
    public string StartDate { get; init; } = string.Empty;
    public string EndDate { get; init; } = string.Empty;
}
