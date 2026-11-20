namespace DormFix.Domain.Entities;

/// <summary>
/// Dormitory building entity. The official A1-A11 roster is loaded from approved configuration.
/// </summary>
public class Building
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DormFix.Domain.Enums.BuildingArea Area { get; set; }
    public DormFix.Domain.Enums.Gender DesignatedGender { get; set; }
    public int TotalRooms { get; set; }
    public int Capacity { get; set; }

    public ICollection<Room> Rooms { get; set; } = new List<Room>();
}
