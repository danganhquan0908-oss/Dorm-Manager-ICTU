namespace DormFix.Application.DTOs.Residents;

public sealed class ResidentImportPreviewDto
{
    public int TotalRows { get; init; }
    public int AcceptedRows { get; init; }
    public int UpdatedRows { get; init; }
    public int RejectedRows { get; init; }
    public bool CanCommit { get; init; }
    public bool TopologyApproved { get; init; }
    public string? BlockingReason { get; init; }
    public IReadOnlyList<ResidentImportIssueDto> Errors { get; init; } = Array.Empty<ResidentImportIssueDto>();
}
