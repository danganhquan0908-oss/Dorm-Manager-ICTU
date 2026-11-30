namespace DormFix.Domain.Entities;

/// <summary>
/// Append-only audit record for meter index corrections, physical meter replacement, or meter reset.
/// </summary>
public class MeterReadingAdjustment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UtilityMeterRecordId { get; set; }
    public UtilityMeterRecord? UtilityMeterRecord { get; set; }
    public int? PreviousElectricNewIndex { get; set; }
    public int? NewElectricIndex { get; set; }
    public int? PreviousWaterNewIndex { get; set; }
    public int? NewWaterIndex { get; set; }
    public string? PreviousElectricMeterCode { get; set; }
    public string? NewElectricMeterCode { get; set; }
    public string? PreviousWaterMeterCode { get; set; }
    public string? NewWaterMeterCode { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int AdjustedBy { get; set; }
    public User? Adjuster { get; set; }
    public DateTime AdjustedAt { get; set; } = DateTime.UtcNow;
}
