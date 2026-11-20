using DormFix.Domain.Enums;
using DormFix.Domain.Interfaces;

namespace DormFix.Application.Services.TriageRules;

/// <summary>
/// Triage rule evaluating priority based on equipment category matrix and high-priority operational keywords.
/// (e.g., major water leaks, total power outage, broken lock/security).
/// </summary>
public class CategoryMatrixRule : ITriageRule
{
    public int Order => 20;
    public string RuleName => nameof(CategoryMatrixRule);

    public PriorityLevel? Evaluate(TriageContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var description = context.Description ?? string.Empty;
        var activeKeywords = context.Keywords?.Where(k => k.IsActive && !k.IsNegativeMatch).ToList() ?? new();

        // 1. Check for High priority keywords in description
        var highKeywords = activeKeywords
            .Where(k => k.TargetPriority == PriorityLevel.High)
            .Select(k => k.Keyword)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToList();

        if (highKeywords.Count == 0)
        {
            highKeywords = new List<string>
            {
                "mất nước", "ngập", "rò rỉ", "bể ống", "vỡ ống", "mất điện", "hỏng khóa", "không khóa được", "kẹt cửa"
            };
        }

        foreach (var keyword in highKeywords)
        {
            if (description.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return PriorityLevel.High;
            }
        }

        // 2. Check category default priority if configured to High
        if (context.Category != null)
        {
            if (context.Category.DefaultPriority == PriorityLevel.High ||
                context.Category.DefaultPriority == PriorityLevel.Critical)
            {
                return context.Category.DefaultPriority;
            }

            // Categories like "Điện", "Nước" inherently warrant High priority if serious
            var catName = context.Category.Name.ToLowerInvariant();
            if (catName.Contains("điện") || catName.Contains("nước"))
            {
                // If category is Electricity or Water and description mentions failure/leak
                if (description.Contains("hỏng", StringComparison.OrdinalIgnoreCase) ||
                    description.Contains("chảy", StringComparison.OrdinalIgnoreCase) ||
                    description.Contains("mất", StringComparison.OrdinalIgnoreCase))
                {
                    return PriorityLevel.High;
                }
            }
        }

        return null;
    }
}
