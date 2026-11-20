using DormFix.Application.Interfaces;
using DormFix.Domain.Enums;
using DormFix.Domain.Interfaces;

namespace DormFix.Application.Services;

/// <summary>
/// Orchestrates auto-triage evaluation using the Chain of Responsibility / Strategy pattern.
/// Evaluates incident reports across registered ITriageRule implementations.
/// </summary>
public class AutoTriageEngine : IAutoTriageEngine
{
    private readonly IReadOnlyList<ITriageRule> _rules;

    public AutoTriageEngine(IEnumerable<ITriageRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = rules.OrderBy(r => r.Order).ToList();
    }

    public PriorityLevel Triage(TriageContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        foreach (var rule in _rules)
        {
            var result = rule.Evaluate(context);
            if (result.HasValue)
            {
                return result.Value;
            }
        }

        return PriorityLevel.Normal;
    }
}
