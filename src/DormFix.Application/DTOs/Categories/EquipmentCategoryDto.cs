using DormFix.Domain.Enums;

namespace DormFix.Application.DTOs.Categories;

/// <summary>
/// Data transfer object for equipment category.
/// </summary>
public class EquipmentCategoryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public PriorityLevel DefaultPriority { get; set; }
    public string DefaultPriorityName => DefaultPriority.ToString();
    public bool IsActive { get; set; }
}
