namespace DormFix.Application.DTOs.Incidents;

/// <summary>
/// Data transfer object for photographic/media attachment.
/// </summary>
public class ReportAttachmentDto
{
    public int Id { get; set; }
    public string FileUrl { get; set; } = string.Empty;
    public string MediaType { get; set; } = "image/jpeg";
    public long FileSize { get; set; }
}
