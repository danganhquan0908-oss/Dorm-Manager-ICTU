namespace DormFix.Domain.Entities;

/// <summary>
/// Photographic or media attachment uploaded with an incident report (max 3 images).
/// </summary>
public class ReportAttachment
{
    public int Id { get; set; }
    public int ReportId { get; set; }
    public IncidentReport? IncidentReport { get; set; }
    public string FileUrl { get; set; } = string.Empty;
    public string MediaType { get; set; } = "image/jpeg";
    public long FileSize { get; set; }
    public string StorageKey { get; set; } = string.Empty;
}
