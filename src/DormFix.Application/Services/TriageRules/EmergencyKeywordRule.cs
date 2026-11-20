using DormFix.Domain.Enums;
using DormFix.Domain.Interfaces;

namespace DormFix.Application.Services.TriageRules;

/// <summary>
/// Triage rule that checks for emergency flags and critical keywords (e.g. fire, electric shock, explosion).
/// Features contextual negative match exclusion (e.g., 'cháy bóng đèn' will not trigger fire emergency).
/// </summary>
public class EmergencyKeywordRule : ITriageRule
{
    public int Order => 10;
    public string RuleName => nameof(EmergencyKeywordRule);

    public PriorityLevel? Evaluate(TriageContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Immediate SOS flag
        if (context.IsEmergency)
        {
            return PriorityLevel.Critical;
        }

        var description = context.Description ?? string.Empty;
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var activeKeywords = context.Keywords?.Where(k => k.IsActive).ToList() ?? new();

        // 1. Identify negative contextual exclusion keywords (e.g., "cháy bóng đèn", "hỏng nhẹ")
        var negativeKeywords = activeKeywords
            .Where(k => k.IsNegativeMatch)
            .Select(k => k.Keyword)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToList();

        // Work on a cleaned description where negative phrases are sanitized to avoid false triggers
        var sanitizedDescription = description;
        foreach (var neg in negativeKeywords)
        {
            if (sanitizedDescription.Contains(neg, StringComparison.OrdinalIgnoreCase))
            {
                // Mask the negative phrase so inner keywords (like "cháy" inside "cháy bóng đèn") are neutralized
                sanitizedDescription = sanitizedDescription.Replace(neg, "[EXCLUDED]", StringComparison.OrdinalIgnoreCase);
            }
        }

        // 2. Built-in emergency keywords fallback if DB keywords list is empty or minimal
        var criticalKeywords = activeKeywords
            .Where(k => !k.IsNegativeMatch && k.TargetPriority == PriorityLevel.Critical)
            .Select(k => k.Keyword)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToList();

        if (criticalKeywords.Count == 0)
        {
            criticalKeywords = new List<string>
            {
                "cháy", "chập điện", "chập", "rò điện", "bốc khói", "nổ", "nguy hiểm", "sập trần", "khẩn cấp", "giật điện"
            };
        }

        foreach (var keyword in criticalKeywords)
        {
            if (sanitizedDescription.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return PriorityLevel.Critical;
            }
        }

        return null;
    }
}
