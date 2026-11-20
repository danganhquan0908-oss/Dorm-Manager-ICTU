using DormFix.Domain.Entities;

namespace DormFix.Domain.Interfaces;

/// <summary>
/// Encapsulates the context required by ITriageRule implementations during priority evaluation.
/// </summary>
public class TriageContext
{
    public string Description { get; set; } = string.Empty;
    public int CategoryId { get; set; }
    public EquipmentCategory? Category { get; set; }
    public bool IsEmergency { get; set; }
    public IReadOnlyList<TriageKeyword> Keywords { get; set; } = Array.Empty<TriageKeyword>();

    public TriageContext()
    {
    }

    public TriageContext(
        string description,
        int categoryId,
        EquipmentCategory? category = null,
        bool isEmergency = false,
        IReadOnlyList<TriageKeyword>? keywords = null)
    {
        Description = description ?? string.Empty;
        CategoryId = categoryId;
        Category = category;
        IsEmergency = isEmergency;
        Keywords = keywords ?? Array.Empty<TriageKeyword>();
    }
}
