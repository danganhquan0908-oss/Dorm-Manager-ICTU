using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Equipment category (e.g., Điện, Nước, Nội thất, Mạng/Wifi, Hạ tầng, Khác).
/// </summary>
public class EquipmentCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public PriorityLevel DefaultPriority { get; set; } = PriorityLevel.Normal;
    public bool IsActive { get; set; } = true;

    public ICollection<IncidentReport> IncidentReports { get; set; } = new List<IncidentReport>();
}
