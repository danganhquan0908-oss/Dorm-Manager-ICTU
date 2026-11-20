using DormFix.Domain.Enums;
using DormFix.Domain.Interfaces;

namespace DormFix.Application.Interfaces;

/// <summary>
/// Service abstraction for automatically evaluating incident reports and assigning priority levels.
/// </summary>
public interface IAutoTriageEngine
{
    /// <summary>
    /// Evaluates the triage context across the chain of ITriageRule implementations.
    /// </summary>
    PriorityLevel Triage(TriageContext context);
}
