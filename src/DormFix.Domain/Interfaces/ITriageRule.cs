using DormFix.Domain.Entities;
using DormFix.Domain.Enums;

namespace DormFix.Domain.Interfaces;

/// <summary>
/// Strategy pattern interface for auto-triage priority evaluation rules.
/// Evaluates an incident's context and determines priority level, or returns null to delegate down the chain.
/// </summary>
public interface ITriageRule
{
    /// <summary>
    /// Execution order of the rule in the triage evaluation chain (lower runs first).
    /// </summary>
    int Order { get; }

    /// <summary>
    /// Identifier or descriptive name of the rule.
    /// </summary>
    string RuleName { get; }

    /// <summary>
    /// Evaluates the incident context to assign a priority, or returns null if this rule does not match.
    /// </summary>
    PriorityLevel? Evaluate(TriageContext context);
}
