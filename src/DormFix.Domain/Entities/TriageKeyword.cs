using DormFix.Domain.Enums;

namespace DormFix.Domain.Entities;

/// <summary>
/// Keywords used by the Auto-Triage Engine to classify incident reports.
/// IsNegativeMatch supports contextual exclusion (e.g., "cháy bóng đèn" reduces priority vs "cháy").
/// </summary>
public class TriageKeyword
{
    public int Id { get; set; }
    public string Keyword { get; set; } = string.Empty;
    public PriorityLevel TargetPriority { get; set; } = PriorityLevel.Critical;
    public bool IsNegativeMatch { get; set; } = false;
    public bool IsActive { get; set; } = true;
}
