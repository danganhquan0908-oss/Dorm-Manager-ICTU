using DormFix.Domain.Enums;
using DormFix.Domain.Interfaces;

namespace DormFix.Application.Services.TriageRules;

/// <summary>
/// Final fallback rule in the triage chain that assigns Normal priority.
/// </summary>
public class DefaultFallbackRule : ITriageRule
{
    public int Order => 100;
    public string RuleName => nameof(DefaultFallbackRule);

    public PriorityLevel? Evaluate(TriageContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Category?.DefaultPriority ?? PriorityLevel.Normal;
    }
}
