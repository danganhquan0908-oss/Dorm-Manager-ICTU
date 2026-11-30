namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Monthly KPI metrics and archived history count for the Warden dashboard.
/// </summary>
public class IncidentSummaryDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public int TotalThisMonth { get; set; }
    public int ResolvedThisMonth { get; set; }
    public int ResolvedRatePercent { get; set; }
    public int ArchivedClosedCount { get; set; }
}
