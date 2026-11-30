namespace DormFix.Domain.Entities;

/// <summary>
/// Monthly electricity and water meter index reading recorded for a dormitory room.
/// </summary>
public class UtilityMeterRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int RoomId { get; set; }
    public Room? Room { get; set; }
    public int PeriodMonth { get; set; }
    public int PeriodYear { get; set; }
    public int ElectricOldIndex { get; set; }
    public int ElectricNewIndex { get; set; }
    public int WaterOldIndex { get; set; }
    public int WaterNewIndex { get; set; }
    public string? ElectricMeterCode { get; set; }
    public string? WaterMeterCode { get; set; }
    public int RecordedBy { get; set; }
    public User? Recorder { get; set; }
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;

    public ICollection<MeterReadingAdjustment> Adjustments { get; set; } = new List<MeterReadingAdjustment>();
}
