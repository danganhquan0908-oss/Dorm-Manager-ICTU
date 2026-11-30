namespace DormFix.Domain.Entities;

/// <summary>
/// Dormitory room entity belonging to a Building.
/// </summary>
public class Room
{
    public int Id { get; set; }
    public int BuildingId { get; set; }
    public Building? Building { get; set; }
    public string RoomNumber { get; set; } = string.Empty;
    public int Floor { get; set; }
    public int CurrentOccupancy { get; set; }
    public string? QrToken { get; set; }
    public int Capacity { get; set; } = 4;
    public bool HasAirConditioner { get; set; }
    public bool HasWaterHeater { get; set; }
    public DormFix.Domain.Enums.RoomStatus? ConfiguredStatus { get; set; }

    public ICollection<User> Users { get; set; } = new List<User>();
    public ICollection<RoomAssignment> Assignments { get; set; } = new List<RoomAssignment>();
    public ICollection<IncidentReport> IncidentReports { get; set; } = new List<IncidentReport>();
    public ICollection<UtilityMeterRecord> UtilityMeterRecords { get; set; } = new List<UtilityMeterRecord>();
    public ICollection<RoomUtilityBill> UtilityBills { get; set; } = new List<RoomUtilityBill>();
}
