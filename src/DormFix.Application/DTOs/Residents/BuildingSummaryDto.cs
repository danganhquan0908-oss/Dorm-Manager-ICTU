namespace DormFix.Application.DTOs.Residents;

public sealed class BuildingSummaryDto
{
    public int Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Area { get; init; } = string.Empty;
    public string DesignatedGender { get; init; } = string.Empty;
    public int TotalRooms { get; init; }
    public int Capacity { get; init; }
    public bool HasFullAmenities { get; init; }
    public string DefaultAmenities { get; init; } = string.Empty;
}
